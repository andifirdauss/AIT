namespace AIThread.Common.DTOs;

public sealed record RepoMemoryFindingDto(
    Guid Id,
    string Text,
    string File,
    int Line,
    string Commit,
    string Model,
    string Confidence,
    string State = "pending")
{
    public string Module { get; init; } = "";
    public string? Reason { get; init; }
}

public sealed record RepoDraftModuleDto(string Module, string Current, string Proposed, string? Wiki, bool ManualWiki,
    bool Removal, IReadOnlyList<RepoMemoryFindingDto> Findings);
public sealed record RepoDraftDto(string Version, string Commit, bool Stale, IReadOnlyList<RepoDraftModuleDto> Modules, bool ObserveOnly = false);
public sealed record RepoDraftReviewRequest(string Version, Guid[] Ids, string Action, string? Text = null);
public sealed record RepoDraftPublishRequest(string Version);
public sealed record TeamKnowledgeDto(bool Enabled, bool CheckoutAvailable, bool Offline, string? Branch, string? Commit,
    IReadOnlyList<TeamKnowledgeItem> Findings);
public sealed record TeamKnowledgeItem(string Module, string Text, string File, int Line);

public sealed record RepoMemoryStatusDto(Guid ProjectId, string ProjectName, string CurrentCommit, string? ScannedCommit,
    bool IsStale, bool IsScanning, DateTime? ScannedAt)
{
    public int? QuickScanEligible { get; init; }
    public int QuickScanCompleted { get; init; }
    public int? DeepScanEligible { get; init; }
    public int DeepScanCompleted { get; init; }
    public int DeepScanReused { get; init; }
    public bool DeepScanPublished { get; init; }
    public bool DeepScanComplete { get; init; }
    public bool HasDraft { get; init; }
    public int PendingCount { get; init; }
    public int UnchangedCount { get; init; }
    public int AutomaticCount { get; init; }
    public bool TechnicalOnly { get; init; }
    public bool IsDeepScanning { get; init; }
    public string? BlockedReason { get; init; }
    public IReadOnlyList<RepoMemoryFindingDto> Findings { get; init; } = [];
}
