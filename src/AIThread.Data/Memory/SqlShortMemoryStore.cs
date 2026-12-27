using System.Data;
using AIThread.Common.Enums;
using AIThread.Data.Cache;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Data.Memory;

// Short memory in a relational database (table ShortMemories), created on first use.
// IsConnected is the outcome of the last operation or probe; while it is false, reading it re-probes in the
// background at most every ProbeInterval, so the store recovers by itself once the database is back.
public sealed class SqlShortMemoryStore : IShortMemoryStore
{
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(15);

    private readonly MemoryStoreConnection _connection;
    private readonly DbContextOptions<ShortMemoryDbContext> _options;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;
    private volatile bool _connected;
    private volatile bool _reportedDown;
    private long _lastProbeTicks;
    private int _probing;

    private readonly bool _existingFile;

    public SqlShortMemoryStore(MemoryStoreConnection connection, ILogger logger) : this(connection, logger, false) { }

    internal SqlShortMemoryStore(MemoryStoreConnection connection, ILogger logger, bool live)
    {
        _connection = connection;
        _logger = logger;
        // Settings initialize the target through Open. A missing share is an outage, not an empty database.
        _existingFile = live && connection.Provider == MemoryStoreProvider.Sqlite;
        _options = (_existingFile ? connection.ExistingSqlite() : connection).BuildDbContextOptions<ShortMemoryDbContext>();
    }

    public bool IsConnected
    {
        get
        {
            if (!_connected) ProbeInBackground();
            return _connected;
        }
    }

    // Creates the table when needed. Returns false (and logs) when the database cannot be reached.
    // Tujuan: Memastikan database short memory dapat dijangkau dan tabelnya tersedia.
    // Edge case: kegagalan koneksi dicatat lalu false dikembalikan agar store dapat pulih lewat probe berikutnya.
    public async Task<bool> ProbeAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Exchange(ref _lastProbeTicks, DateTime.UtcNow.Ticks);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            await db.ShortMemories.AnyAsync(cancellationToken);
            _connected = true;
            _reportedDown = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Logged once per outage, not on every background probe.
            if (!_reportedDown) _logger.LogWarning(ex, "Short memory store {Store} is not reachable.", _connection.Describe());
            _reportedDown = true;
            _connected = false;
        }
        return _connected;
    }

    // Tujuan: Menyimpan record short memory melalui context yang dikelola store.
    // Proses: operasi dibungkus RunAsync agar koneksi dan kegagalan store ditangani konsisten.
    public Task SaveAsync(ShortMemoryRecord record) => RunAsync(async db =>
    {
        var row = await db.ShortMemories.FirstOrDefaultAsync(r => r.Id == record.Id);
        Save(db, row, record);
        await db.SaveChangesAsync();
        return true;
    });

    // Compare and write in one serializable transaction: never overwrite a change made after a pull.
    internal async Task<(bool Accepted, ShortMemoryRecord? Stored)> TryApplyAsync(
        Guid id, ShortMemoryRecord? expected, ShortMemoryRecord? next, CancellationToken ct, bool strict = false)
    {
        await using var db = await OpenAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var row = await db.ShortMemories.FirstOrDefaultAsync(r => r.Id == id, ct);
        var current = row is null ? null : ToRecord(row);
        if (current == next) return (!strict || current == expected, current);
        if (current != expected) return (false, current);

        if (next is null) db.ShortMemories.Remove(row!);
        else Save(db, row, next);
        await db.SaveChangesAsync(ct);
        // Timestamp precision and empty string handling vary by server. Compare future edits with
        // what the provider actually persisted, not the possibly higher precision client input.
        if (next is not null && _connection.Provider is MemoryStoreProvider.PostgreSql or MemoryStoreProvider.MySql or MemoryStoreProvider.Oracle)
            next = ToRecord(await db.ShortMemories.AsNoTracking().SingleAsync(r => r.Id == id, ct));
        await transaction.CommitAsync(ct);
        return (true, next);
    }

    private static void Save(ShortMemoryDbContext db, ShortMemoryRow? row, ShortMemoryRecord record)
    {
        if (row is null)
        {
            row = new ShortMemoryRow { Id = record.Id };
            db.ShortMemories.Add(row);
        }

        row.ProjectId = record.ProjectId;
        row.ProjectKey = record.ProjectKey;
        row.ProjectName = record.ProjectName;
        row.Type = record.Type;
        row.Label = record.Label;
        row.Description = record.Description;
        row.SourceThreadId = record.SourceThreadId;
        row.CreatedAt = record.CreatedAt;
        row.Module = record.Module;
        row.ExtraModules = record.ExtraModules;
        row.Layers = record.Layers;
        row.Kind = record.Kind;
        row.Area = record.Area;
        row.Keywords = record.Keywords;
        row.LabelVersion = record.LabelVersion;
        row.LegacyLabel = record.LegacyLabel;
        row.ReviewReason = record.ReviewReason;
        row.RelabelAttempts = record.RelabelAttempts;
    }

    // Tujuan: Mengambil satu record short memory berdasarkan ID.
    // Edge case: ID yang tidak ditemukan menghasilkan null.
    public Task<ShortMemoryRecord?> GetAsync(Guid id) => RunAsync(async db =>
    {
        var row = await db.ShortMemories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        return row is null ? null : ToRecord(row);
    });

    // Tujuan: Mengambil seluruh short memory terbaru lebih dulu.
    // Edge case: hasil kosong tetap berupa daftar read-only kosong.
    public Task<IReadOnlyList<ShortMemoryRecord>> GetAllAsync() => RunAsync<IReadOnlyList<ShortMemoryRecord>>(async db =>
        (await db.ShortMemories.AsNoTracking().OrderByDescending(r => r.CreatedAt).ToListAsync()).Select(ToRecord).ToList());

    // Tujuan: Mengambil record yang dibuat sebelum atau tepat pada cutoff untuk proses konsolidasi.
    // Edge case: cutoff diperlakukan sebagai batas inklusif.
    public Task<IReadOnlyList<ShortMemoryRecord>> GetCreatedBeforeAsync(DateTime cutoffUtc) => RunAsync<IReadOnlyList<ShortMemoryRecord>>(async db =>
        (await db.ShortMemories.AsNoTracking().Where(r => r.CreatedAt <= cutoffUtc).OrderByDescending(r => r.CreatedAt).ToListAsync())
            .Select(ToRecord).ToList());

    // Tujuan: Menghapus short memory berdasarkan ID.
    // Edge case: ID yang tidak ada menghasilkan false.
    public Task<bool> DeleteAsync(Guid id) => RunAsync(async db =>
        await db.ShortMemories.Where(r => r.Id == id).ExecuteDeleteAsync() > 0);

    private async Task<T> RunAsync<T>(Func<ShortMemoryDbContext, Task<T>> action)
    {
        try
        {
            await using var db = await OpenAsync(CancellationToken.None);
            var result = await action(db);
            _connected = true;
            return result;
        }
        catch
        {
            _connected = false;
            Interlocked.Exchange(ref _lastProbeTicks, DateTime.UtcNow.Ticks);
            throw;
        }
    }

    private async Task<ShortMemoryDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        var db = new ShortMemoryDbContext(_options);
        if (_schemaReady) return db;

        await _schemaLock.WaitAsync(cancellationToken);
        try
        {
            if (!_schemaReady)
            {
                if (_existingFile) await db.Database.OpenConnectionAsync(cancellationToken);
                else await MemorySchema.EnsureAsync(_connection, db, (c, ct) => c.ShortMemories.AnyAsync(ct), cancellationToken);
                await MemorySchema.EnsureColumnsAsync<ShortMemoryRow>(db, cancellationToken,
                    [nameof(ShortMemoryRow.ProjectKey), nameof(ShortMemoryRow.ProjectName), .. MemorySchema.LabelColumns]);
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

    private void ProbeInBackground()
    {
        var last = new DateTime(Interlocked.Read(ref _lastProbeTicks), DateTimeKind.Utc);
        if (DateTime.UtcNow - last < ProbeInterval) return;
        if (Interlocked.CompareExchange(ref _probing, 1, 0) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await ProbeAsync();
            }
            finally
            {
                Interlocked.Exchange(ref _probing, 0);
            }
        });
    }

    private static ShortMemoryRecord ToRecord(ShortMemoryRow r) =>
        new(r.Id, r.ProjectId, r.Type, r.Label, r.Description, r.SourceThreadId, r.CreatedAt, r.ProjectKey, r.ProjectName,
            r.Module, r.Layers, r.Kind, r.Area, r.Keywords, r.LabelVersion, r.LegacyLabel, r.ReviewReason, r.RelabelAttempts, r.ExtraModules);
}
