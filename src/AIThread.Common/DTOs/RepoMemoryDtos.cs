namespace AIThread.Common.DTOs;

public sealed record RepoMemoryStatusDto(Guid ProjectId, string ProjectName, string CurrentCommit, string? ScannedCommit,
    bool IsStale, bool IsScanning, DateTime? ScannedAt)
{
    public string? BlockedReason { get; init; }
}
