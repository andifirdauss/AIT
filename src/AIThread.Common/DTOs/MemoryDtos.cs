using AIThread.Common.Enums;
using AIThread.Common.Memory;

namespace AIThread.Common.DTOs;

// Label is the display label (MemoryLabels.Display) once labeled, the old free label before. Labeled is false for
// memory written by an older version that MemoryRelabelWorker has not relabeled yet.
public record MemoryItemDto(
    Guid Id,
    MemoryLevel Level,
    MemoryType Type,
    Guid? ProjectId,
    string? ProjectName,
    string Label,
    string Description,
    Guid? SourceThreadId,
    DateTime CreatedAt,
    DateTime? PromotedAt,
    int HitCount,
    string? ProjectKey = null,
    string? Module = null,
    IReadOnlyList<MemoryLayer>? Layers = null,
    MemoryKind? Kind = null,
    string? Area = null,
    IReadOnlyList<string>? Keywords = null,
    bool Labeled = false,
    string? LegacyLabel = null,
    string? ReviewReason = null,
    IReadOnlyList<string>? ExtraModules = null,
    string? GitAuthor = null,
    string? GitBranch = null,
    string? GitCommit = null,
    // Where the source thread's change is (GitChangeTracker): its state in the author's clone, its place seen from here,
    // and the note the planner reads when it is not in this branch.
    GitChangeState? GitState = null,
    MemoryGitPlace? GitPlace = null,
    string? GitNote = null,
    // The source is a commit made outside AIT (SourceThreadId is its ingest id, GitCommit the commit), not a thread.
    bool FromCommit = false,
    int? BusinessPageVersion = null);

// What the planner scans to pick topics without reading descriptions. Labeled entries carry the structured label;
// unlabeled ones (older memory waiting for relabeling) only Label. Change entries also carry their title.
public record MemoryIndexEntry(
    Guid Id,
    MemoryLevel Level,
    MemoryType Type,
    string Label,
    DateTime CreatedAt,
    string? Module = null,
    IReadOnlyList<MemoryLayer>? Layers = null,
    MemoryKind? Kind = null,
    string? Area = null,
    IReadOnlyList<string>? Keywords = null,
    int HitCount = 0,
    IReadOnlyList<string>? ExtraModules = null,
    // The headline of a change entry (MemoryKind.Change), so a label line tells which change it is.
    string? Title = null,
    Guid? SourceThreadId = null,
    // Set when the entry's change is not in the branch checked out here (GitChangeTracker.PresenceAsync).
    string? GitNote = null)
{
    public bool Labeled => Module is not null && Kind is not null;
    public MemorySelection? Selection { get; init; }

    // Main module first, then the extra ones.
    public IReadOnlyList<string> Modules => MemoryLabels.AllModules(Module, ExtraModules);
}

public record MemoryHistoryContent(string Label, string Description, string? Module, string? ExtraModules, string? Layers,
    MemoryKind? Kind, string? Area, string? Keywords, int? LabelVersion, string? LegacyLabel, string? ReviewReason);

public record MemoryHistoryDto(Guid Id, int Version, DateTime CreatedAt, MemoryHistoryContent Content, bool CanRestore);

public record MemoryHistoryPage(Guid MemoryId, string CurrentHash, MemoryHistoryContent Current,
    IReadOnlyList<MemoryHistoryDto> Versions, int? NextBefore);

public record MemoryHistoryRestoreRequest(Guid? ProjectId, bool Knowledge, string ExpectedHash);

public record MemoryQuery(
    MemoryLevel? Level,
    MemoryType? Type,
    Guid? ProjectId,
    string? Search,
    int Page = 1,
    int PageSize = 50,
    string? Module = null,
    MemoryLayer? Layer = null,
    MemoryKind? Kind = null,
    bool? Labeled = null,
    bool? NeedsReview = null,
    // Export only: the unit test catalog of the projects goes along (project memory, no search text).
    bool IncludeUnitTests = true,
    // Export only: the test accounts and testing settings of the projects go along (same conditions).
    bool IncludeTestAccounts = true,
    // With ProjectId: project memory from a change that has not reached this environment (ChangePresence) is left out;
    // memory without a source thread stays.
    string? Environment = null)
{
    // Project-scoped knowledge consumers only. The management list still includes excluded entries.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ActiveOnly { get; init; }
}

// Every memory is written with its full label. Module (the main one) and ExtraModules (other modules the same fact
// concerns, at most 3) are resolved against the project's module list (a new name becomes a module); keywords are
// normalized to PascalCase, at most 16.
public record SaveMemoryRequest(
    MemoryType Type,
    Guid? ProjectId,
    string Module,
    MemoryKind Kind,
    IReadOnlyList<string> Keywords,
    string Description,
    IReadOnlyList<MemoryLayer>? Layers = null,
    string? Area = null,
    IReadOnlyList<string>? ExtraModules = null);

// The planner's two-layer search: Module (and optionally Layer/Kind) narrows the list, Keywords rank inside it.
// Text is free text (a prompt or an old-style query) used to detect modules and keywords when they are not given.
public record MemorySearch(
    Guid? ProjectId,
    string? Module = null,
    MemoryLayer? Layer = null,
    MemoryKind? Kind = null,
    IReadOnlyList<string>? Keywords = null,
    string? Text = null,
    int Take = 25,
    IReadOnlyList<string>? Modules = null);

// RedisConnected is the state of the short memory store, whatever its provider (name kept for API compatibility).
// ShortStore/LongStore name where each level is kept (menu Setting → Penyimpanan memory).
public record MemoryStatsDto(
    int ShortCount,
    int LongCount,
    int ProjectCount,
    int KnowledgeCount,
    bool RedisConnected,
    string? ShortStore = null,
    string? LongStore = null,
    int UnlabeledCount = 0,
    int ReviewCount = 0,
    bool ShortOffline = false,
    bool LongOffline = false,
    int SyncConflicts = 0);

public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

public record MemoryEvidence(int ChangedFiles, string? UnitTests, bool RolledBack, DateTime? ConfirmedAt, DateTime? RetiredAt,
    DateTime ReferenceDate, bool Expired, int Confidence);
public record MemorySelection(double Score, double LabelBonus, IReadOnlyList<string> Matches, IReadOnlyList<string> Modules, bool Recent);
public record MemoryCandidate(Guid First, Guid Second, string Reason, double Similarity, string? FirstValue, string? SecondValue);
public record MemoryAssessment(MemoryItemDto Item, string Version, MemoryEvidence Evidence);
public record SmartMemoryReport(IReadOnlyList<MemoryAssessment> Items, IReadOnlyList<MemoryCandidate> Candidates,
    IReadOnlyList<MemoryIndexEntry> Selected, int Total, int ExpiryDays);
public record SmartMemoryDecision(Guid ProjectId, string Version, string Action);

// One line of the planner's memory map: how many labeled memories a module has, per layer and per kind.
public record MemoryModuleSummary(
    string Module,
    bool Knowledge,
    int Count,
    IReadOnlyDictionary<MemoryLayer, int> Layers,
    IReadOnlyDictionary<MemoryKind, int> Kinds);
