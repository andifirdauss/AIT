using System.Data;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Data.Memory;

internal static partial class LongMemoryReplica
{
    public static Task<MemoryConflictDto?> ReviewAsync(DbContext local, DbContext remote, Guid binding, Conflict conflict,
        ResolveMemoryConflictRequest? request, CancellationToken ct) => conflict.Entity switch
    {
        nameof(LongMemory) => ReviewAsync<LongMemory>(local, remote, binding, conflict.Ids, request, ct),
        nameof(ProjectModule) => ReviewAsync<ProjectModule>(local, remote, binding, conflict.Ids, request, ct),
        nameof(CodeMapEntry) => ReviewAsync<CodeMapEntry>(local, remote, binding, conflict.Ids, request, ct),
        nameof(ModuleMergeLog) => ReviewAsync<ModuleMergeLog>(local, remote, binding, conflict.Ids, request, ct),
        nameof(RepositoryIntegration) => ReviewAsync<RepositoryIntegration>(local, remote, binding, conflict.Ids, request, ct),
        nameof(SharedKnowledgeSnapshot) => ReviewAsync<SharedKnowledgeSnapshot>(local, remote, binding, conflict.Ids, request, ct),
        _ => throw new ArgumentOutOfRangeException(nameof(conflict))
    };

    private static async Task<MemoryConflictDto?> ReviewAsync<T>(DbContext local, DbContext remote, Guid binding, Guid[] ids,
        ResolveMemoryConflictRequest? request, CancellationToken ct) where T : BaseEntity
    {
        // Same lock order as the worker. Stage the remote changes before taking SQLite's writer lock;
        // a local change in the meantime rolls the uncommitted upload back.
        await using var upstream = request is null ? null : await remote.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var theirs = await ReadAsync<T>(remote, ids, ct);
        var ours = await ReadAsync<T>(local, ids, ct);
        var common = new Dictionary<Guid, Stamp>();
        foreach (var id in ids)
        {
            var checkpoint = await local.Database.SqlQuery<Checkpoint>($"""
                SELECT Id, Hash, Hits, Accessed FROM MemoryReplicaCheckpoint WHERE Entity = {typeof(T).Name} AND Id = {id}
                """).SingleOrDefaultAsync(ct);
            if (checkpoint is not null) common.Add(id, new(checkpoint.Hash, checkpoint.Hits, checkpoint.Accessed));
        }
        using var fingerprints = new Fingerprints();
        Stamp?[] Stamps(Dictionary<Guid, T> rows) => ids.Select(id => fingerprints.Get(rows.GetValueOrDefault(id))).ToArray();
        var left = Stamps(ours);
        var right = Stamps(theirs);
        var version = MemoryConflictReview.Version(new { binding, Entity = typeof(T).Name, ids, common, left, right });
        if (request is not null && request.Version != version) return null;
        if (!IsConflict()) return null;
        var preview = MemoryConflictReview.Preview(typeof(T).Name, version,
            ours.Values.OrderBy(row => row.Id).ToArray(), theirs.Values.OrderBy(row => row.Id).ToArray());
        if (request is null) return preview;
        MemoryConflictReview.Validate(preview, request);

        var selected = request.Choice == MemoryConflictChoice.Server ? theirs : ours;
        if (typeof(T) == typeof(RepositoryIntegration) && selected.Values.OfType<RepositoryIntegration>().Any(row => RepositoryRegistry.ReadLink(row) is null))
            throw new MemoryConflictValidationException(Lang.T("Metadata integrasi tidak valid. Pilih sisi lain atau perbaiki integrasi terlebih dahulu.",
                "Invalid integration metadata. Choose the other side or fix the integration first."));
        // Keep both originals detached for history capture, including when merging into the local version.
        if (request.Choice == MemoryConflictChoice.Merge || typeof(T) == typeof(LongMemory) && ours.Count > 0 && theirs.Count > 0)
        {
            var merged = (T)local.Entry(selected.Values.Single()).CurrentValues.ToObject();
            if (request.Choice == MemoryConflictChoice.Merge)
            {
                merged.UpdatedAt = DateTime.UtcNow;
                if (merged is LongMemory memory) memory.Description = request.Description!;
                else if (merged is ProjectModule module) module.Description = request.Description!;
            }
            if (merged is LongMemory next && left[0] is { } a && right[0] is { } b)
            {
                var original = common.GetValueOrDefault(next.Id)?.Hits ?? 0;
                if (a.Hits >= original && b.Hits >= original)
                {
                    next.HitCount = (int)Math.Min(int.MaxValue, (long)a.Hits + b.Hits - original);
                    var accessed = Math.Max(a.Accessed, b.Accessed);
                    next.LastAccessedAt = accessed < 0 ? null : new DateTime(accessed, DateTimeKind.Utc);
                }
            }
            selected = new() { [merged.Id] = merged };
        }

        var stored = Stamps(selected);
        if (!stored.SequenceEqual(right))
        {
            if (!await ReplaceAsync(remote, theirs, selected, ct)) return null;
            // Reload the actual value (provider timestamp precision / empty strings) before acknowledging it.
            selected = await ReadAsync<T>(remote, ids, ct);
            stored = Stamps(selected);
        }
        await using var live = await local.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var currentLocal = await ReadAsync<T>(local, ids, ct);
        if (!left.SequenceEqual(Stamps(currentLocal))) return null;
        if (!stored.SequenceEqual(left) && !await ReplaceAsync(local, currentLocal, selected, ct)) return null;
        for (var i = 0; i < ids.Length; i++) await SaveCheckpointAsync<T>(local, ids[i], stored[i], ct);
        await upstream!.CommitAsync(ct);
        await live.CommitAsync(CancellationToken.None);
        return preview;

        bool IsConflict()
        {
            if (ids.Length == 1) return !TryMerge(common.GetValueOrDefault(ids[0]), left[0], right[0], out _);
            // A rename or deletion may have split a previously connected group. Never include a
            // now-unrelated row in a whole-group decision; let the next pass regroup it.
            foreach (var id in ids)
            {
                if (Collides(ours.GetValueOrDefault(id), theirs) || Collides(theirs.GetValueOrDefault(id), ours)) continue;
                return false;
            }
            return true;

            static bool Collides(T? row, Dictionary<Guid, T> others) => NaturalKey(row) is { } key && others.Values.Any(other =>
                other.Id != row!.Id && string.Equals(key, NaturalKey(other), StringComparison.OrdinalIgnoreCase));
        }
    }

    private static async Task<bool> ReplaceAsync<T>(DbContext db, Dictionary<Guid, T> before, Dictionary<Guid, T> after,
        CancellationToken ct) where T : BaseEntity
    {
        if (typeof(T) == typeof(LongMemory))
        {
            var source = after.Values.SingleOrDefault();
            using var fingerprints = new Fingerprints();
            Apply(db, [], before.Values.SingleOrDefault(), source, fingerprints.Get(source));
        }
        else
        {
            // Recheck natural keys, including a new owner with a different id outside the reviewed set.
            foreach (var row in after.Values)
            {
                var key = row switch
                {
                    ProjectModule m => (nameof(m.ProjectKey), nameof(m.Name), m.ProjectKey, m.Name),
                    CodeMapEntry e => (nameof(e.ProjectKey), nameof(e.Path), e.ProjectKey, e.Path),
                    RepositoryIntegration r => (nameof(r.SourceKey), nameof(r.Name), r.SourceKey, r.Name),
                    _ => default
                };
                if (key.Item1 is null) continue;
                var (scope, field, project, name) = key;
                var owners = await db.Set<T>().Where(item => EF.Property<string>(item, scope).ToLower() == project.ToLower()
                    && EF.Property<string>(item, field).ToLower() == name.ToLower()).Select(item => item.Id).ToListAsync(ct);
                if (owners.Any(id => !before.ContainsKey(id))) return false;
            }
            // Release unique keys before inserts even for a swap or a replacement with a different id.
            if (before.Count > 0)
            {
                db.RemoveRange(before.Values);
                await db.SaveChangesAsync(ct);
            }
            db.AddRange(after.Values);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }
}
