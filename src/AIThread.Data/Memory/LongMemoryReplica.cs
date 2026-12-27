using System.Buffers;
using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Common.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Data.Memory;

// The live SQLite database is also the offline journal. Comparing with the last shared version captures
// bulk writes and deletions even when they bypass EF tracking or leave UpdatedAt untouched.
internal static partial class LongMemoryReplica
{
    private const int BatchSize = 200;

    internal sealed record Conflict(string Entity, Guid[] Ids);

    public static async Task SyncAsync(DbContext local, DbContext remote, Dictionary<string, Conflict> conflicts, CancellationToken cancellationToken)
    {
        await local.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS MemoryReplicaCheckpoint (
                Entity TEXT NOT NULL, Id TEXT NOT NULL, Hash TEXT NOT NULL, Hits INTEGER NOT NULL,
                Accessed INTEGER NOT NULL, PRIMARY KEY (Entity, Id)
            ) WITHOUT ROWID
            """, cancellationToken);

        if (local is LongMemoryDbContext)
        {
            await SyncTableAsync<LongMemory>(local, remote, conflicts, cancellationToken);
            return;
        }

        await SyncTableAsync<ProjectModule>(local, remote, conflicts, cancellationToken);
        await SyncTableAsync<CodeMapEntry>(local, remote, conflicts, cancellationToken);
        await SyncTableAsync<RepositoryIntegration>(local, remote, conflicts, cancellationToken);
        await SyncTableAsync<SharedKnowledgeSnapshot>(local, remote, conflicts, cancellationToken);
        await SyncTableAsync<ModuleMergeLog>(local, remote, conflicts, cancellationToken);
    }

    private sealed record Stamp(string Hash, int Hits, long Accessed);
    private static readonly Stamp UnseenPublication = new("", 0, -1);
    private sealed record Checkpoint(Guid Id, string Hash, int Hits, long Accessed);

    private sealed class Versions
    {
        public Stamp? Common;
        public Stamp? Local;
        public Stamp? Remote;
    }

    private static async Task SyncTableAsync<T>(DbContext local, DbContext remote, Dictionary<string, Conflict> conflicts, CancellationToken ct) where T : BaseEntity
    {
        var versions = new Dictionary<Guid, Versions>();
        var checkpoints = local.Database.SqlQuery<Checkpoint>($"SELECT Id, Hash, Hits, Accessed FROM MemoryReplicaCheckpoint WHERE Entity = {typeof(T).Name}");
        await foreach (var item in checkpoints.AsAsyncEnumerable().WithCancellation(ct))
            versions.Add(item.Id, new Versions { Common = new Stamp(item.Hash, item.Hits, item.Accessed) });

        // Stream both scans, retaining fingerprints, not descriptions, replay JSON or merge histories.
        // This pass is only a candidate list. No write locks or network transaction span these scans.
        using var fingerprints = new Fingerprints();
        var localKeys = await ScanAsync<T>(local, versions, fingerprints, true, ct);
        var remoteKeys = await ScanAsync<T>(remote, versions, fingerprints, false, ct);
        var collisions = new Dictionary<Guid, HashSet<Guid>>();
        var changed = versions.Where(p => p.Value.Common != p.Value.Local || p.Value.Common != p.Value.Remote);
        // Release deleted natural keys before considering replacements with a new id.
        var ordered = changed.Where(p => p.Value.Common is not null).Concat(changed.Where(p => p.Value.Common is null));
        foreach (var batch in ordered.Select(p => p.Key).Chunk(BatchSize))
        {
            await using var upstream = await remote.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var theirs = await ReadAsync<T>(remote, batch, ct);
            // Re-read under the SQLite writer lock only after the remote payload has arrived. A local edit
            // during either scan is merged here, not overwritten by the earlier snapshot.
            await using var live = await local.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var ours = await ReadAsync<T>(local, batch, ct);
            List<(Guid Id, Stamp? Next)>? uploads = null;
            foreach (var id in batch)
            {
                var left = ours.GetValueOrDefault(id);
                var right = theirs.GetValueOrDefault(id);
                var common = versions[id].Common;
                var a = fingerprints.Get(left);
                var b = fingerprints.Get(right);
                if (a == b && a == common) continue;
                if (!TryMerge(common, a, b, out var next))
                {
                    Track(id, NaturalKey(left));
                    Track(id, NaturalKey(right));
                    continue;
                }

                var source = next?.Hash == a?.Hash ? left : right;
                var key = NaturalKey(source);
                if (key is not null && (Occupied(localKeys, key, id) || Occupied(remoteKeys, key, id)))
                {
                    Track(id, key);
                    continue;
                }
                if (a != next) Apply(local, localKeys, left, source, next);
                if (b != next)
                {
                    Apply(remote, remoteKeys, right, source, next);
                    (uploads ??= []).Add((id, next));
                }
                // First persist what we actually observed upstream, including any hits just folded in.
                // A failed upload leaves the merged result as a normal, retryable local edit.
                if (b != common) await SaveCheckpointAsync<T>(local, id, b, ct);
            }

            await local.SaveChangesAsync(ct);
            await live.CommitAsync(ct);
            local.ChangeTracker.Clear();

            // Never hold the live database's writer lock across network I/O. A local edit during upload
            // remains different from the acknowledged version and is picked up on the next pass.
            if (uploads is not null) await remote.SaveChangesAsync(ct);
            await upstream.CommitAsync(ct);
            remote.ChangeTracker.Clear();
            if (uploads is null) continue;
            await using var ack = await local.Database.BeginTransactionAsync(CancellationToken.None);
            foreach (var (id, next) in uploads) await SaveCheckpointAsync<T>(local, id, next, CancellationToken.None);
            await ack.CommitAsync(CancellationToken.None);
        }
        // The same key may have been created under different ids, or a rename may touch another
        // conflicting row. Present the whole connected set as one decision, never two overwrites.
        foreach (var group in collisions.Values.Distinct())
        {
            var ids = group.Order().ToArray();
            conflicts.Add($"{typeof(T).Name}:{ids[0]:D}", new Conflict(typeof(T).Name, ids));
        }

        void Track(Guid id, string? key)
        {
            if (!collisions.TryGetValue(id, out var group)) collisions[id] = group = [id];
            if (key is null) return;
            Join(localKeys);
            Join(remoteKeys);

            void Join(Dictionary<string, Guid> keys)
            {
                if (!keys.TryGetValue(key, out var owner) || group.Contains(owner)) return;
                if (!collisions.TryGetValue(owner, out var previous))
                {
                    group.Add(owner);
                    collisions[owner] = group;
                    return;
                }
                foreach (var other in previous)
                {
                    group.Add(other);
                    collisions[other] = group;
                }
            }
        }
    }

    private static async Task<Dictionary<string, Guid>> ScanAsync<T>(DbContext db, Dictionary<Guid, Versions> versions,
        Fingerprints fingerprints, bool local, CancellationToken ct) where T : BaseEntity
    {
        var keys = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        if (typeof(T) == typeof(SharedKnowledgeSnapshot))
        {
            // Publications are immutable, including retirements. Poll only IDs, never the whole team's
            // history of findings every minute. New or missing IDs still get the locked full-row comparison.
            await foreach (var id in db.Set<T>().Select(row => row.Id).AsAsyncEnumerable().WithCancellation(ct))
            {
                if (!versions.TryGetValue(id, out var value)) versions.Add(id, value = new Versions());
                if (local) value.Local = value.Common ?? UnseenPublication;
                else value.Remote = value.Common ?? UnseenPublication;
            }
            return keys;
        }
        await foreach (var row in db.Set<T>().AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!versions.TryGetValue(row.Id, out var value)) versions.Add(row.Id, value = new Versions());
            var stamp = fingerprints.Get(row);
            if (stamp == value.Common) stamp = value.Common;
            if (local) value.Local = stamp;
            else value.Remote = stamp;
            if (NaturalKey(row) is { } key) keys[key] = row.Id;
        }
        return keys;
    }

    private static Task<Dictionary<Guid, T>> ReadAsync<T>(DbContext db, Guid[] ids, CancellationToken ct) where T : BaseEntity =>
        db.Set<T>().AsNoTracking().Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);

    private static string? NaturalKey(BaseEntity? row) => row switch
    {
        ProjectModule module => module.ProjectKey + "\0" + module.Name,
        CodeMapEntry entry => entry.ProjectKey + "\0" + entry.Path,
        RepositoryIntegration link => link.SourceKey + "\0" + link.Name,
        _ => null
    };

    private static bool Occupied(Dictionary<string, Guid> keys, string key, Guid id) =>
        keys.TryGetValue(key, out var owner) && owner != id;

    private static void Apply<T>(DbContext db, Dictionary<string, Guid> keys, T? old, T? next, Stamp? merged) where T : BaseEntity
    {
        if (NaturalKey(old) is { } previous) keys.Remove(previous);
        if (NaturalKey(next) is { } current) keys[current] = next!.Id;
        if (next is null) db.Remove(old!);
        else if (old is null) db.Add(next);
        // Preserve original values for automatic revision capture, including downloads into the local replica.
        else if (old is LongMemory memory)
        {
            // The content source may be this very row. Attach before changing its counters so EF sees the delta.
            var entry = db.Attach(old);
            if (!ReferenceEquals(old, next)) entry.CurrentValues.SetValues(next);
            memory.HitCount = merged!.Hits;
            memory.LastAccessedAt = merged.Accessed < 0 ? null : new DateTime(merged.Accessed, DateTimeKind.Utc);
        }
        else db.Update(next);
    }

    private sealed class Fingerprints : IDisposable
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private readonly Utf8JsonWriter _writer;

        public Fingerprints() => _writer = new Utf8JsonWriter(_buffer);
        public void Dispose() => _writer.Dispose();

        public Stamp? Get<T>(T? row) where T : BaseEntity
        {
            if (row is null) return null;
            // Reads update only these fields. Keep them out of the content hash so a lookup does not turn
            // a colleague's edit into a conflict. All callers supply detached rows.
            if (row is not LongMemory memory) return new Stamp(Hash(row), 0, -1);
            var hits = memory.HitCount;
            var accessed = memory.LastAccessedAt;
            memory.HitCount = 0;
            memory.LastAccessedAt = null;
            var hash = Hash(row);
            memory.HitCount = hits;
            memory.LastAccessedAt = accessed;
            return new Stamp(hash, hits, accessed?.Ticks ?? -1);
        }

        private string Hash<T>(T row)
        {
            _buffer.ResetWrittenCount();
            _writer.Reset();
            JsonSerializer.Serialize(_writer, row);
            _writer.Flush();
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(_buffer.WrittenSpan, hash);
            return Convert.ToHexString(hash);
        }
    }

    private static bool TryMerge(Stamp? common, Stamp? local, Stamp? remote, out Stamp? next)
    {
        if (local == remote || remote == common) { next = local; return true; }
        if (local == common) { next = remote; return true; }
        next = null;
        // Deletion wins over access-only changes, never over a content edit.
        if (local is null || remote is null) return (local ?? remote)?.Hash == common?.Hash;
        if (local.Hash != remote.Hash && local.Hash != common?.Hash && remote.Hash != common?.Hash) return false;
        var content = local.Hash == common?.Hash ? remote : local;
        var original = common?.Hits ?? 0;
        if (local.Hits < original || remote.Hits < original) return false;
        var hits = Math.Min(int.MaxValue, (long)local.Hits + remote.Hits - original);
        next = content with { Hits = (int)hits, Accessed = Math.Max(local.Accessed, remote.Accessed) };
        return true;
    }

    private static Task SaveCheckpointAsync<T>(DbContext db, Guid id, Stamp? next, CancellationToken ct) => next is null
        ? db.Database.ExecuteSqlAsync($"DELETE FROM MemoryReplicaCheckpoint WHERE Entity = {typeof(T).Name} AND Id = {id}", ct)
        : db.Database.ExecuteSqlAsync($"""
            INSERT INTO MemoryReplicaCheckpoint (Entity, Id, Hash, Hits, Accessed)
            VALUES ({typeof(T).Name}, {id}, {next.Hash}, {next.Hits}, {next.Accessed})
            ON CONFLICT (Entity, Id) DO UPDATE SET Hash = excluded.Hash, Hits = excluded.Hits, Accessed = excluded.Accessed
            """, ct);
}
