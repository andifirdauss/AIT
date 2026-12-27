using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Security;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Data.Memory;

// Only editable memory content belongs in a revision. Never persist a navigation graph, replay state,
// source metadata, or usage counters in the snapshot, and never roll those fields back on restore.
public static class MemoryHistoryCapture
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LongMemoryHistory>(e =>
        {
            e.ToTable("LongMemoryHistories");
            e.Property(x => x.ProjectKey).HasMaxLength(MemorySchema.ProjectKeyLength);
            e.Property(x => x.SnapshotHash).HasMaxLength(64).IsRequired();
            e.HasOne<LongMemory>().WithMany().HasForeignKey(x => x.MemoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.MemoryId, x.Version }).IsUnique();
            e.HasIndex(x => x.ProjectKey);
        });
    }

    private static MemoryHistoryContent Content(LongMemory m) => new(m.Label, m.Description, m.Module,
        m.ExtraModules, m.Layers, m.Kind, m.Area, m.Keywords, m.LabelVersion, m.LegacyLabel, m.ReviewReason);

    private static string? Mask(string? value) => value is null ? null :
        SecretRules.Redact(value, true, null, static (_, _) => "[redacted]");

    private static MemoryHistoryContent Mask(MemoryHistoryContent value) => new(Mask(value.Label)!,
        Mask(value.Description)!, Mask(value.Module), Mask(value.ExtraModules), Mask(value.Layers), value.Kind,
        Mask(value.Area), Mask(value.Keywords), value.LabelVersion, Mask(value.LegacyLabel), Mask(value.ReviewReason));

    public static MemoryHistoryContent Preview(LongMemory row) => Mask(Content(row));

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // Bind a preview to the active backend, live state and latest revision (including an edit followed by undo).
    public static string CurrentHash(LongMemory row, Guid binding, int version) => Hash(JsonSerializer.Serialize(new
    {
        binding, version, row.Id, row.Type, row.ProjectKey, row.ProjectId, row.CreatedAt, row.UpdatedAt,
        row.SourceThreadId, row.PromotedAt, row.SummaryReplayJson, Content = Content(row)
    }));

    private sealed record Snapshot(Guid MemoryId, string? ProjectKey, MemoryType Type, DateTime CreatedAt, MemoryHistoryContent Content);

    public static MemoryHistoryContent? Read(LongMemoryHistory revision, LongMemory row)
    {
        if (revision.MemoryId != row.Id || revision.ProjectKey != row.ProjectKey ||
            revision.SnapshotHash != Hash(revision.SnapshotJson)) return null;
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(revision.SnapshotJson);
            return snapshot is { Content: { Label: not null, Description: not null } } && snapshot.MemoryId == row.Id &&
                snapshot.Type == row.Type && snapshot.ProjectKey == row.ProjectKey && snapshot.CreatedAt == row.CreatedAt
                ? Mask(snapshot.Content) : null;
        }
        catch (JsonException) { return null; }
    }

    public static bool CanRestore(MemoryHistoryContent current, MemoryHistoryContent value) =>
        current.Kind != MemoryKind.Lesson && value.Kind != MemoryKind.Lesson && current != value;

    public static void Restore(LongMemory row, MemoryHistoryContent value)
    {
        row.Label = value.Label;
        row.Description = value.Description;
        row.Module = value.Module;
        row.ExtraModules = value.ExtraModules;
        row.Layers = value.Layers;
        row.Kind = value.Kind;
        row.Area = value.Area;
        row.Keywords = value.Keywords;
        row.LabelVersion = value.LabelVersion;
        row.LegacyLabel = value.LegacyLabel;
        row.ReviewReason = value.ReviewReason;
        row.UpdatedAt = DateTime.UtcNow;
    }

    private static List<LongMemoryHistory>? Changes(DbContext db)
    {
        List<LongMemoryHistory>? changes = null;
        foreach (var entry in db.ChangeTracker.Entries<LongMemory>())
        {
            if (entry.State != EntityState.Modified || !entry.Properties.Any(p => p.IsModified &&
                p.Metadata.Name is not (nameof(LongMemory.HitCount) or nameof(LongMemory.LastAccessedAt) or nameof(LongMemory.UpdatedAt)))) continue;
            var original = (LongMemory)entry.OriginalValues.ToObject();
            var content = Content(original);
            if (content == Content(entry.Entity)) continue;
            // Knowledge must be explicitly unowned. Never let an unkeyed project leak into that namespace.
            if (original.Type == MemoryType.Project ? string.IsNullOrWhiteSpace(original.ProjectKey) :
                original.Type != MemoryType.Knowledge || original.ProjectKey != null || original.ProjectId != null) continue;
            var json = JsonSerializer.Serialize(new Snapshot(original.Id, original.ProjectKey, original.Type,
                original.CreatedAt, Mask(content)));
            (changes ??= []).Add(new LongMemoryHistory
            {
                MemoryId = original.Id, ProjectKey = original.ProjectKey,
                SnapshotJson = json, SnapshotHash = Hash(json)
            });
        }
        return changes;
    }

    // One grouped query per batch, not per item. The unique index makes competing writes fail atomically
    // instead of assigning the same revision twice. A failed SaveChanges may leave pending rows tracked.
    private static IQueryable<Latest> Versions(DbContext db, Guid[] ids) => db.Set<LongMemoryHistory>()
        .Where(x => ids.Contains(x.MemoryId)).GroupBy(x => x.MemoryId).Select(g => new Latest(g.Key, g.Max(x => x.Version)));

    private sealed record Latest(Guid Id, int Version);

    private static void Add(DbContext db, List<LongMemoryHistory> changes, Dictionary<Guid, int> versions)
    {
        foreach (var pending in db.ChangeTracker.Entries<LongMemoryHistory>().Where(e => e.State == EntityState.Added &&
                     changes.Any(x => x.MemoryId == e.Entity.MemoryId)).ToArray())
            pending.State = EntityState.Detached;
        foreach (var revision in changes) revision.Version = versions.GetValueOrDefault(revision.MemoryId) + 1;
        db.AddRange(changes);
    }

    internal static void Capture(DbContext db)
    {
        if (Changes(db) is not { } changes) return;
        Add(db, changes, Versions(db, changes.Select(x => x.MemoryId).ToArray()).ToDictionary(x => x.Id, x => x.Version));
    }

    internal static async Task CaptureAsync(DbContext db, CancellationToken ct)
    {
        if (Changes(db) is not { } changes) return;
        Add(db, changes, await Versions(db, changes.Select(x => x.MemoryId).ToArray()).ToDictionaryAsync(x => x.Id, x => x.Version, ct));
    }
}
