using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Data.Memory;

// Live memory and its module catalog use the local replica for an external store. Explicit Open* calls
// still address the actual target, as do the independent git, testing and unit-test features.
public sealed class LongMemoryStore(IDbContextFactory<AIThreadDbContext> mainFactory, MemoryReplicaPaths? replicas = null,
    ILogger<LongMemoryStore>? logger = null)
{
    private volatile Backend _current = Backend.Create(MemoryStoreConnection.Default);
    private readonly SemaphoreSlim _sync = new(1, 1);

    public bool HasReplica => _current.Replica is not null;
    public bool RemoteConnected => _current.Connected;
    public int SyncConflicts => _current.Conflicts.Count;
    public DateTime? LastSynchronizedAtUtc => _current.LastSynchronizedAtUtc;
    public IReadOnlyList<string> ConflictDetails => _current.Conflicts.Keys.ToArray();

    public MemoryStoreConnection Connection => _current.Connection;
    public Guid BindingId => _current.Id;

    // False when long memory lives in the main database, where deleting a project cascades to its memories.
    public bool IsExternal => _current.Options is not null;

    public string Description => _current.Connection.Provider == MemoryStoreProvider.Default
        ? Lang.T("Database utama AIT", "Main AIT database")
        : _current.Connection.Describe();

    public Task<ILongMemoryDb> CreateAsync(CancellationToken cancellationToken = default) => _current.Live.OpenAsync(mainFactory, cancellationToken);

    // Module and repository registries, code map and merge log live alongside long memory.
    public Task<IMemoryCatalogDb> CreateCatalogAsync(CancellationToken cancellationToken = default) => _current.Live.OpenCatalogAsync(mainFactory, cancellationToken);

    // The unit test catalog of the projects, kept in the same database as long memory.
    public Task<IUnitTestDb> CreateUnitTestsAsync(CancellationToken cancellationToken = default) => _current.OpenUnitTestsAsync(mainFactory, cancellationToken);

    // The test accounts and testing settings of the projects, kept in the same database as long memory.
    public Task<ITestingDb> CreateTestingAsync(CancellationToken cancellationToken = default) => _current.OpenTestingAsync(mainFactory, cancellationToken);

    // The git state of the threads' changes (ThreadChange), kept in the same database as long memory.
    public Task<IGitTrackingDb> CreateGitAsync(CancellationToken cancellationToken = default) => _current.OpenGitAsync(mainFactory, cancellationToken);

    // Invalid settings throw before anything changes.
    // Tujuan: Mengganti backend memory aktif setelah validasi konfigurasi selesai.
    // Edge case: konfigurasi sama tidak memicu pembuatan backend baru; replica lokal disiapkan untuk koneksi relasional.
    public void Configure(MemoryStoreConnection connection)
    {
        if (connection == _current.Connection) return;
        var next = Backend.Create(connection, live: replicas is not null);
        if (replicas is not null && connection.IsRelational)
        {
            next.Replica = Backend.Create(replicas.Local("long", connection));
            next.Connected = false;
        }
        _current = next;
    }

    // Tujuan: Menyelaraskan replica lokal dengan store remote secara serial agar perubahan tidak tertukar antar endpoint.
    // Edge case: kegagalan koneksi remote ditandai offline dan replica lokal tetap digunakan; pembatalan tidak ditelan.
    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        if (!HasReplica) return;
        await _sync.WaitAsync(cancellationToken);
        try
        {
            // Capture both endpoints as one binding: a settings change must not replay A's edits into B.
            var remote = _current;
            if (remote.Replica is not { } local) return;
            try
            {
                var conflicts = new Dictionary<string, LongMemoryReplica.Conflict>();
                await using (var source = await remote.OpenAsync(mainFactory, cancellationToken))
                await using (var copy = await local.OpenAsync(mainFactory, cancellationToken))
                    await LongMemoryReplica.SyncAsync((DbContext)copy, (DbContext)source, conflicts, cancellationToken);
                await using (var source = await remote.OpenCatalogAsync(mainFactory, cancellationToken))
                await using (var copy = await local.OpenCatalogAsync(mainFactory, cancellationToken))
                    await LongMemoryReplica.SyncAsync((DbContext)copy, (DbContext)source, conflicts, cancellationToken);

                remote.Conflicts = conflicts;
                remote.LastSynchronizedAtUtc = DateTime.UtcNow;
                remote.Connected = true;
                remote.ReportedDown = false;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && MemoryReplicaPaths.IsStoreFailure(ex))
            {
                remote.Connected = false;
                if (!remote.ReportedDown)
                    logger?.LogWarning("Long memory sync interrupted ({Provider}, {Reason}); using local replica.", remote.Connection.Provider, ex.GetBaseException().GetType().Name);
                remote.ReportedDown = true;
            }
        }
        finally { _sync.Release(); }
    }

    public async Task<MemoryConflictDto?> ReviewConflictAsync(string key, ResolveMemoryConflictRequest? request, CancellationToken ct)
    {
        await _sync.WaitAsync(ct);
        try
        {
            var remote = _current;
            if (remote.Replica is not { } local || !remote.Conflicts.TryGetValue(key, out var conflict)) return null;
            var catalog = conflict.Entity != nameof(LongMemory);
            await using DbContext source = catalog ? (DbContext)await remote.OpenCatalogAsync(mainFactory, ct) : (DbContext)await remote.OpenAsync(mainFactory, ct);
            await using DbContext copy = catalog ? (DbContext)await local.OpenCatalogAsync(mainFactory, ct) : (DbContext)await local.OpenAsync(mainFactory, ct);
            var preview = await LongMemoryReplica.ReviewAsync(copy, source, remote.Id, conflict, request, ct);
            if (request is not null && preview is not null)
            {
                var remaining = new Dictionary<string, LongMemoryReplica.Conflict>(remote.Conflicts);
                remaining.Remove(key);
                remote.Conflicts = remaining;
            }
            return preview;
        }
        catch (DbUpdateConcurrencyException) { return null; }
        catch (Exception ex) when (MemoryReplicaPaths.IsStoreFailure(ex))
        {
            throw new MemoryConflictUnavailableException();
        }
        finally { _sync.Release(); }
    }

    // A database for the given settings that is not put in use, e.g. to copy memories into it.
    public Task<ILongMemoryDb> OpenAsync(MemoryStoreConnection connection, CancellationToken cancellationToken = default) =>
        Target(connection).OpenAsync(mainFactory, cancellationToken);

    // The catalog next to long memory in a database that is not put in use, e.g. to copy it there.
    public Task<IMemoryCatalogDb> OpenCatalogAsync(MemoryStoreConnection connection, CancellationToken cancellationToken = default) =>
        Target(connection).OpenCatalogAsync(mainFactory, cancellationToken);

    // The unit test catalog next to long memory in a database that is not put in use, e.g. to copy it there.
    public Task<IUnitTestDb> OpenUnitTestsAsync(MemoryStoreConnection connection, CancellationToken cancellationToken = default) =>
        Target(connection).OpenUnitTestsAsync(mainFactory, cancellationToken);

    // The testing data next to long memory in a database that is not put in use, e.g. to copy it there.
    public Task<ITestingDb> OpenTestingAsync(MemoryStoreConnection connection, CancellationToken cancellationToken = default) =>
        Target(connection).OpenTestingAsync(mainFactory, cancellationToken);

    private Backend Target(MemoryStoreConnection connection)
    {
        var current = _current;
        return connection == current.Connection ? current : Backend.Create(connection);
    }

    private sealed class Backend(
        MemoryStoreConnection connection,
        DbContextOptions<LongMemoryDbContext>? options,
        DbContextOptions<MemoryCatalogDbContext>? catalogOptions,
        DbContextOptions<UnitTestDbContext>? unitTestOptions,
        DbContextOptions<TestingDbContext>? testingOptions,
        DbContextOptions<GitTrackingDbContext>? gitOptions)
    {
        private readonly SemaphoreSlim _schemaLock = new(1, 1);
        private volatile bool _schemaReady;
        private volatile bool _catalogReady;
        private volatile bool _unitTestsReady;
        private volatile bool _testingReady;
        private volatile bool _gitReady;

        public MemoryStoreConnection Connection => connection;
        public Guid Id { get; } = Guid.NewGuid();
        public DbContextOptions<LongMemoryDbContext>? Options => options;
        public Backend? Replica { get; set; }
        public Backend Live => Replica ?? this;
        public volatile bool Connected = true;
        public volatile Dictionary<string, LongMemoryReplica.Conflict> Conflicts = [];
        public DateTime? LastSynchronizedAtUtc;
        public bool ReportedDown;

        public static Backend Create(MemoryStoreConnection connection, bool live = false)
        {
            if (connection.Provider == MemoryStoreProvider.Default) return new Backend(connection, null, null, null, null, null);
            var target = live && connection.Provider == MemoryStoreProvider.Sqlite ? connection.ExistingSqlite() : connection;
            return new Backend(connection, target.BuildDbContextOptions<LongMemoryDbContext>(), target.BuildDbContextOptions<MemoryCatalogDbContext>(),
                target.BuildDbContextOptions<UnitTestDbContext>(), target.BuildDbContextOptions<TestingDbContext>(),
                target.BuildDbContextOptions<GitTrackingDbContext>());
        }

        private async Task EnsureAsync<T>(T db, Func<T, CancellationToken, Task> probe, CancellationToken ct) where T : DbContext
        {
            // Guard every feature using this file, not just memory. A Git worker must not recreate a missing store.
            if (Replica is not null && connection.Provider == MemoryStoreProvider.Sqlite)
                await db.Database.OpenConnectionAsync(ct);
            await MemorySchema.EnsureAsync(connection, db, probe, ct);
        }

        // A context of its own, so an external store made by a release without git tracking gets the table on first use.
        // Rows written before a switch of store are not copied: each AIT writes its threads again when it next looks at them.
        public async Task<IGitTrackingDb> OpenGitAsync(IDbContextFactory<AIThreadDbContext> mainFactory, CancellationToken cancellationToken)
        {
            if (gitOptions is null) return await mainFactory.CreateDbContextAsync(cancellationToken);

            var db = new GitTrackingDbContext(gitOptions);
            if (_gitReady) return db;

            await _schemaLock.WaitAsync(cancellationToken);
            try
            {
                if (!_gitReady)
                {
                    await EnsureAsync(db, (c, ct) => c.ThreadChanges.AnyAsync(ct), cancellationToken);
                    await MemorySchema.EnsureTablesAsync(db, cancellationToken, "ProjectEnvironments", "ChangePresences", "CommitIngestSettings", "IngestedCommits", "TeamActivities", "DeploymentEvents");
                    await MemorySchema.EnsureColumnsAsync<ThreadChange>(db, cancellationToken, nameof(ThreadChange.Ingested));
                    await MemorySchema.EnsureColumnsAsync<CommitIngestSettings>(db, cancellationToken, nameof(CommitIngestSettings.IgnoreWorkingBranch));
                    await MemorySchema.EnsureColumnsAsync<IngestedCommit>(db, cancellationToken, nameof(IngestedCommit.PatchId), nameof(IngestedCommit.Branch));
                    _gitReady = true;
                }
                return db;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
            finally
            {
                _schemaLock.Release();
            }
        }

        // A context of its own, so an external store made by a release without testing data gets these tables on first
        // use (creating the unit test catalog's tables again would fail).
        public async Task<ITestingDb> OpenTestingAsync(IDbContextFactory<AIThreadDbContext> mainFactory, CancellationToken cancellationToken)
        {
            if (testingOptions is null) return await mainFactory.CreateDbContextAsync(cancellationToken);

            var db = new TestingDbContext(testingOptions);
            if (_testingReady) return db;

            await _schemaLock.WaitAsync(cancellationToken);
            try
            {
                if (!_testingReady)
                {
                    // The tables are created together, so probing one tells whether they exist.
                    await EnsureAsync(db, (c, ct) => c.TestAccounts.AnyAsync(ct), cancellationToken);
                    _testingReady = true;
                }
                return db;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
            finally
            {
                _schemaLock.Release();
            }
        }

        // A context of its own, so an external store made by a release without the catalog gets these tables on first use
        // (creating the module list's tables again would fail).
        public async Task<IUnitTestDb> OpenUnitTestsAsync(IDbContextFactory<AIThreadDbContext> mainFactory, CancellationToken cancellationToken)
        {
            if (unitTestOptions is null) return await mainFactory.CreateDbContextAsync(cancellationToken);

            var db = new UnitTestDbContext(unitTestOptions);
            if (_unitTestsReady) return db;

            await _schemaLock.WaitAsync(cancellationToken);
            try
            {
                if (!_unitTestsReady)
                {
                    // The three tables are created together, so probing one tells whether they exist.
                    await EnsureAsync(db, (c, ct) => c.UnitTestCases.AnyAsync(ct), cancellationToken);
                    _unitTestsReady = true;
                }
                return db;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
            finally
            {
                _schemaLock.Release();
            }
        }

        public async Task<IMemoryCatalogDb> OpenCatalogAsync(IDbContextFactory<AIThreadDbContext> mainFactory, CancellationToken cancellationToken)
        {
            if (catalogOptions is null) return await mainFactory.CreateDbContextAsync(cancellationToken);

            var db = new MemoryCatalogDbContext(catalogOptions);
            if (_catalogReady) return db;

            await _schemaLock.WaitAsync(cancellationToken);
            try
            {
                if (!_catalogReady)
                {
                    await EnsureAsync(db, (c, ct) => c.ProjectModules.AnyAsync(ct), cancellationToken);
                    await MemorySchema.EnsureTablesAsync(db, cancellationToken, "RepositoryIntegrations", "SharedKnowledgeSnapshots");
                    _catalogReady = true;
                }
                return db;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
            finally
            {
                _schemaLock.Release();
            }
        }

        public async Task<ILongMemoryDb> OpenAsync(IDbContextFactory<AIThreadDbContext> mainFactory, CancellationToken cancellationToken)
        {
            if (options is null) return await mainFactory.CreateDbContextAsync(cancellationToken);

            var db = new LongMemoryDbContext(options);
            if (_schemaReady) return db;

            await _schemaLock.WaitAsync(cancellationToken);
            try
            {
                if (!_schemaReady)
                {
                    await EnsureAsync(db, (c, ct) => c.LongMemories.AnyAsync(ct), cancellationToken);
                    await MemorySchema.EnsureTablesAsync(db, cancellationToken, "LongMemoryHistories");
                    await MemorySchema.EnsureColumnsAsync<LongMemory>(db, cancellationToken,
                        [nameof(LongMemory.ProjectKey), nameof(LongMemory.ProjectName), nameof(LongMemory.SummaryReplayJson),
                            .. MemorySchema.LabelColumns, .. MemorySchema.GitColumns]);
                    _schemaReady = true;
                }
                return db;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
            finally
            {
                _schemaLock.Release();
            }
        }
    }
}
