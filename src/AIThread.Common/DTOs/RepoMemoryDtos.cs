namespace AIThread.Common.DTOs;

public sealed record RepoMemoryFindingDto(
    Guid Id,
    string Text,
    string File,
    int Line,
    string Commit,
    string Model,
    string Confidence,
    string State = "pending");

public sealed record RepoMemoryFindingReviewRequest(string Action, string? Text = null);

public sealed record RepoMemoryStatusDto(Guid ProjectId, string ProjectName, string CurrentCommit, string? ScannedCommit,
    bool IsStale, bool IsScanning, DateTime? ScannedAt)
{
    public int? DeepScanEligible { get; init; }
    public int DeepScanCompleted { get; init; }
    public int DeepScanReused { get; init; }
    public bool DeepScanPublished { get; init; }
    public bool IsDeepScanning { get; init; }
    public string? BlockedReason { get; init; }
    public IReadOnlyList<RepoMemoryFindingDto> Findings { get; init; } = [];
}
