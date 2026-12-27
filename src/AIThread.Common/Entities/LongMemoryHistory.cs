namespace AIThread.Common.Entities;

/// <summary>Immutable snapshot captured before a meaningful long-memory mutation.</summary>
public sealed class LongMemoryHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MemoryId { get; set; }
    public string? ProjectKey { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int Version { get; set; }
    public string SnapshotJson { get; set; } = string.Empty;
    public string SnapshotHash { get; set; } = string.Empty;
}
