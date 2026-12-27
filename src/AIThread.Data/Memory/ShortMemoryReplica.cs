using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Data.Cache;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AIThread.Data.Memory;

// Each target has a separate SQLite file. The local value and its outbox entry are the same row;
// a pending null is a tombstone. Never hold a local transaction while waiting for the network.
internal sealed class ShortMemoryReplica : IShortMemoryStore
{
    private readonly DbContextOptions<ReplicaDb> _options;
    private readonly IShortMemoryStore _remote;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly Guid _binding = Guid.NewGuid();
    private readonly Lock _editGate = new();
    private Guid? _resolving;
    private long _retryAt;
    private Task? _unfinished;
    private volatile bool _connected;
    private volatile bool _writeBlocked;
    private volatile int _conflicts;
    private DateTime? _lastSynchronizedAtUtc;

    public ShortMemoryReplica(MemoryStoreConnection local, IShortMemoryStore remote)
    {
        _options = local.BuildDbContextOptions<ReplicaDb>();
        _remote = remote;
        using var db = new ReplicaDb(_options);
        db.Database.EnsureCreated();
        _conflicts = db.Items.Count(x => x.Conflict);
    }

    // Construction opened the local database. Remote health never gates local access.
    public bool IsConnected => true;
    public bool RemoteConnected => _connected && !_writeBlocked && (_remote is not RedisShortMemoryStore || _remote.IsConnected);
    public int SyncConflicts => _conflicts;
    public DateTime? LastSynchronizedAtUtc => _lastSynchronizedAtUtc;
    public IReadOnlyList<string> ConflictDetails
    {
        get
        {
            using var db = new ReplicaDb(_options);
            return db.Items.Where(x => x.Conflict).Select(x => x.Id.ToString()).ToList();
        }
    }

    public Task SaveAsync(ShortMemoryRecord record) => ChangeAsync(record.Id, record);

    public async Task<bool> DeleteAsync(Guid id)
    {
        // A direct delete can refer to a record created by a teammate since the last pull.
        using (var db = new ReplicaDb(_options))
            if (!db.Items.Any(x => x.Id == id) && await GetAsync(id) is null) return false;
        return await ChangeAsync(id, null);
    }

    private async Task<bool> ChangeAsync(Guid id, ShortMemoryRecord? next)
    {
        while (true)
        {
            lock (_editGate)
            {
                if (_resolving != id)
                {
                    using var db = new ReplicaDb(_options);
                    using var transaction = db.Database.BeginTransaction();
                    var row = db.Items.Find(id);
                    if (next is null && row?.Value is null) return false;
                    if (row is null) db.Items.Add(row = new Item { Id = id });
                    if (!row.Pending) row.Base = row.Value;
                    row.Pending = true;
                    row.Value = next;
                    db.SaveChanges();
                    transaction.Commit();
                    break;
                }
            }
            // Only an edit of the item being resolved may wait for the manual CAS.
            await _exchange.WaitAsync();
            _exchange.Release();
        }

        if (TryEnter())
        {
            try { await PushAsync(id, CancellationToken.None); }
            finally { _exchange.Release(); }
        }
        return true;
    }

    public async Task<ShortMemoryRecord?> GetAsync(Guid id)
    {
        if (TryEnter())
        {
            try
            {
                var result = await ContactAsync(() => _remote.GetAsync(id));
                if (result.Success)
                {
                    using var db = new ReplicaDb(_options);
                    using var transaction = db.Database.BeginTransaction();
                    var value = Merge(db, db.Items.Find(id), result.Value);
                    Commit(db, transaction);
                    return value;
                }
            }
            finally { _exchange.Release(); }
        }
        using var local = new ReplicaDb(_options);
        return local.Items.Find(id)?.Value;
    }

    public Task<IReadOnlyList<ShortMemoryRecord>> GetAllAsync() => ReadAsync(null);
    public Task<IReadOnlyList<ShortMemoryRecord>> GetCreatedBeforeAsync(DateTime cutoffUtc) => ReadAsync(cutoffUtc);

    private async Task<IReadOnlyList<ShortMemoryRecord>> ReadAsync(DateTime? cutoff)
    {
        if (TryEnter())
        {
            try
            {
                var records = new List<ShortMemoryRecord>();
                if (await PullAsync(CancellationToken.None, records, cutoff))
                {
                    records.Sort(static (a, b) => b.CreatedAt.CompareTo(a.CreatedAt));
                    return records;
                }
            }
            finally { _exchange.Release(); }
        }
        using var db = new ReplicaDb(_options);
        // Automatic consolidation consumes the due range and deletes promoted records. Do not let it
        // replace a pending edit by a tombstone; the full list still exposes the edit to the user.
        var query = cutoff is null ? db.Items.AsQueryable() : db.Items.Where(x => !x.Pending);
        return query.Select(x => x.Value).AsEnumerable().OfType<ShortMemoryRecord>()
            .Where(r => cutoff is null || r.CreatedAt <= cutoff).OrderByDescending(r => r.CreatedAt).ToList();
    }

    // The periodic worker forces a probe even in the cooldown window. Foreground calls never queue
    // behind a slow probe, and a failed request does not add a timeout to each subsequent operation.
    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        await _exchange.WaitAsync(cancellationToken);
        try
        {
            if (!await PullAsync(cancellationToken)) return;
            cancellationToken.ThrowIfCancellationRequested();
            using var db = new ReplicaDb(_options);
            var pending = db.Items.Where(x => x.Pending && !x.Conflict).Select(x => x.Id).ToList();
            foreach (var id in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!await PushAsync(id, cancellationToken)) return;
            }
            _writeBlocked = false;
            _lastSynchronizedAtUtc = DateTime.UtcNow;
        }
        finally { _exchange.Release(); }
    }

    private bool TryEnter() => Environment.TickCount64 >= Interlocked.Read(ref _retryAt) && _exchange.Wait(0);

    private async Task<(bool Success, T? Value)> ContactAsync<T>(Func<Task<T>> request, CancellationToken ct = default)
    {
        // Opening Redis or an SQLite file on a disconnected share can block synchronously.
        // Never race a late commit against the next pull, or pile up requests on a stalled share.
        if (_unfinished is { IsCompleted: false }) return (false, default);
        var operation = Task.Run(async () =>
        {
            if (_remote is RedisShortMemoryStore && !_remote.IsConnected) return (Success: false, Value: default(T));
            return (Success: true, Value: await request());
        }, ct);
        _unfinished = operation;
        try
        {
            var response = await operation.WaitAsync(TimeSpan.FromSeconds(ct.CanBeCanceled ? 15 : 2), ct);
            if (response.Success)
            {
                _connected = true;
                Interlocked.Exchange(ref _retryAt, 0);
                return response;
            }
        }
        catch (Exception ex) when (MemoryReplicaPaths.IsStoreFailure(ex))
        {
            // Only remote I/O is guarded. Failures of the durable local write must reach the caller.
        }
        finally
        {
            if (operation.IsCompleted) _unfinished = null;
            else _ = operation.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        _connected = false;
        Interlocked.Exchange(ref _retryAt, Environment.TickCount64 + 15_000);
        return (false, default);
    }

    private async Task<bool> PullAsync(CancellationToken ct, List<ShortMemoryRecord>? records = null, DateTime? cutoff = null)
    {
        var result = await ContactAsync(_remote.GetAllAsync, ct);
        if (!result.Success) return false;
        using var db = new ReplicaDb(_options);
        using var transaction = db.Database.BeginTransaction();
        var local = db.Items.ToDictionary(x => x.Id);
        foreach (var record in result.Value!)
        {
            ct.ThrowIfCancellationRequested();
            local.Remove(record.Id, out var row);
            Include(Merge(db, row, record), row);
        }
        // Missing from a successful full snapshot means deleted, even if the entire server is empty.
        foreach (var row in local.Values) Include(Merge(db, row, null), row);
        Commit(db, transaction);
        return true;

        void Include(ShortMemoryRecord? value, Item? row)
        {
            if (value is not null && (cutoff is null || row?.Pending != true && value.CreatedAt <= cutoff)) records?.Add(value);
        }
    }

    private static ShortMemoryRecord? Merge(ReplicaDb db, Item? row, ShortMemoryRecord? remote)
    {
        if (row is null)
        {
            if (remote is not null) db.Items.Add(new Item { Id = remote.Id, Value = remote });
        }
        else if (row.Pending && row.Value != remote)
        {
            row.Conflict = row.Base != remote;
            return row.Value;
        }
        else if (remote is null) db.Items.Remove(row);
        else
        {
            row.Value = remote;
            row.Base = null;
            row.Pending = row.Conflict = false;
        }
        return remote;
    }

    public async Task<MemoryConflictDto?> ReviewAsync(Guid id, ResolveMemoryConflictRequest? request, CancellationToken ct)
    {
        await _exchange.WaitAsync(ct);
        try
        {
            using var db = new ReplicaDb(_options);
            if (!db.Items.Any(x => x.Id == id && x.Conflict)) return null;
            var remote = await ContactAsync(() => _remote.GetAsync(id), ct);
            if (!remote.Success) throw new MemoryConflictUnavailableException();
            // Sync/reads are excluded by _exchange. Serialize only the final check + CAS with local edits;
            // no live SQLite transaction is held while contacting the remote.
            if (request is not null) lock (_editGate) _resolving = id;
            try
            {
                var row = db.Items.Find(id);
                if (row is not { Pending: true, Conflict: true } || row.Value == remote.Value || row.Base == remote.Value) return null;
                var version = MemoryConflictReview.Version(new { _binding, row.Id, row.Base, row.Value, Server = remote.Value });
                if (request is not null && request.Version != version) return null;
                var preview = MemoryConflictReview.Preview<ShortMemoryRecord>("ShortMemory", version,
                    row.Value is null ? [] : [row.Value], remote.Value is null ? [] : [remote.Value]);
                if (request is null) return preview;
                MemoryConflictReview.Validate(preview, request);
                var next = request.Choice switch
                {
                    MemoryConflictChoice.Server => remote.Value,
                    MemoryConflictChoice.Merge => row.Value! with { Description = request.Description! },
                    _ => row.Value
                };
                var applied = await ApplyRemoteAsync(id, remote.Value, next, ct, strict: true);
                if (!applied.Success)
                {
                    _writeBlocked = true;
                    throw new MemoryConflictUnavailableException();
                }
                if (!applied.Value.Accepted) return null;
                using var transaction = db.Database.BeginTransaction();
                db.ChangeTracker.Clear();
                // A second process may have opened this same replica during the network request.
                var current = db.Items.Find(id);
                if (current is not { Pending: true, Conflict: true } || current.Base != row.Base || current.Value != row.Value) return null;
                current.Pending = false;
                Merge(db, current, applied.Value.Stored);
                Commit(db, transaction);
                return preview;
            }
            finally { if (request is not null) lock (_editGate) _resolving = null; }
        }
        catch (Exception ex) when (MemoryReplicaPaths.IsStoreFailure(ex))
        {
            throw new MemoryConflictUnavailableException();
        }
        finally { _exchange.Release(); }
    }

    private Task<(bool Success, (bool Accepted, ShortMemoryRecord? Stored) Value)> ApplyRemoteAsync(Guid id,
        ShortMemoryRecord? expected, ShortMemoryRecord? next, CancellationToken ct, bool strict = false) =>
        ContactAsync(async () => _remote is SqlShortMemoryStore sql
            ? await sql.TryApplyAsync(id, expected, next, ct, strict)
            : (await ((RedisShortMemoryStore)_remote).TryApplyAsync(id, expected, next, strict), next), ct);

    private async Task<bool> PushAsync(Guid id, CancellationToken ct)
    {
        Item? sent;
        using (var local = new ReplicaDb(_options)) sent = local.Items.Find(id);
        if (sent is not { Pending: true }) return true;
        var result = await ApplyRemoteAsync(sent.Id, sent.Base, sent.Value, ct);
        if (!result.Success)
        {
            // A successful read alone cannot restore write access to a read-only server.
            _writeBlocked = true;
            return false;
        }
        using var db = new ReplicaDb(_options);
        using var transaction = db.Database.BeginTransaction();
        var row = db.Items.Find(sent.Id);
        if (row is not { Pending: true } || row.Base != sent.Base) return true;
        var (accepted, stored) = result.Value;
        if (!accepted) row.Conflict = true;
        else
        {
            // A second local edit may have arrived during this request. Acknowledge only what was sent.
            if (row.Value == sent.Value) row.Value = stored;
            row.Base = stored;
            Merge(db, row, stored);
        }
        Commit(db, transaction);
        return true;
    }

    private void Commit(ReplicaDb db, IDbContextTransaction transaction)
    {
        var changed = db.SaveChanges();
        var count = changed > 0 ? db.Items.Count(x => x.Conflict) : _conflicts;
        transaction.Commit();
        _conflicts = count;
    }

    private sealed class Item
    {
        public Guid Id { get; set; }
        public ShortMemoryRecord? Value { get; set; }
        public ShortMemoryRecord? Base { get; set; }
        public bool Pending { get; set; }
        public bool Conflict { get; set; }
    }

    private sealed class ReplicaDb(DbContextOptions<ReplicaDb> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var converter = new ValueConverter<ShortMemoryRecord?, string>(
                value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<ShortMemoryRecord>(json, (JsonSerializerOptions?)null)!);
            var items = modelBuilder.Entity<Item>();
            items.Property(x => x.Id).ValueGeneratedNever();
            items.Property(x => x.Value).HasConversion(converter);
            items.Property(x => x.Base).HasConversion(converter);
            items.HasIndex(x => x.Pending);
            items.HasIndex(x => x.Conflict);
        }
    }
}
