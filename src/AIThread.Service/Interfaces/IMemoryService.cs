using AIThread.Common.DTOs;
using AIThread.Common.Enums;

namespace AIThread.Service.Interfaces;

public sealed record BriefMemoryIndex(IReadOnlyList<MemoryModuleSummary> Summary, IReadOnlyList<MemoryIndexEntry> Relevant,
    IReadOnlyList<MemoryIndexEntry> Recent)
{
    public IReadOnlyList<MemoryItemDto> Lessons { get; init; } = [];
}

// Short memory lives in Redis for one day, then is consolidated into long memory in the database. Project memory is a
// change log: one Change entry per thread plus one Summary per module (ModuleSummaryWriter).
public interface IMemoryService
{
    Task<SmartMemoryReport> InspectAsync(Guid projectId, string? text, CancellationToken cancellationToken);
    Task DecideAsync(Guid id, SmartMemoryDecision decision, CancellationToken cancellationToken);

    Task<MemoryItemDto> AddShortAsync(SaveMemoryRequest request, Guid? sourceThreadId = null, CancellationToken cancellationToken = default);

    Task<int> SaveLessonsAsync(Guid threadId, string projectKey, IReadOnlyList<SaveMemoryRequest> lessons, CancellationToken cancellationToken);
    Task ForgetLessonsAsync(Guid threadId, CancellationToken cancellationToken);
    Task<IReadOnlyList<MemoryItemDto>> GetLessonsAsync(MemorySearch search, CancellationToken cancellationToken);

    // Labels only (project + knowledge) — what the planner scans first: the two-layer search over free text.
    Task<IReadOnlyList<MemoryIndexEntry>> GetIndexAsync(Guid? projectId, string? query, int take, CancellationToken cancellationToken = default);

    // Layer 1 narrows by module (given, or detected in the text and in the files it names), optionally layer and kind;
    // layer 2 ranks by keywords. Unlabeled memory (older versions) and the business wiki get their own share.
    Task<IReadOnlyList<MemoryIndexEntry>> SearchAsync(MemorySearch search, CancellationToken cancellationToken = default);

    // The planner's memory map: labeled memories per module, layer and kind.
    Task<IReadOnlyList<MemoryModuleSummary>> GetModuleSummaryAsync(Guid? projectId, CancellationToken cancellationToken = default);

    // One snapshot for the initial memory map and both rankings; module descriptions are read separately.
    Task<BriefMemoryIndex> GetBriefIndexAsync(MemorySearch search, int recentTake, CancellationToken cancellationToken = default);

    // The project memory of the modules, written out in full: per module its summary (MemoryKind.Summary) and its newest
    // change entries (MemoryKind.Change), short and long. Without modules, the newest change entries of the project.
    Task<IReadOnlyList<MemoryItemDto>> GetModuleMemoryAsync(Guid? projectId, IReadOnlyList<string> modules, int changesPerModule,
        CancellationToken cancellationToken = default);

    // Full descriptions for the ids the planner decided to read.
    Task<IReadOnlyList<MemoryItemDto>> GetManyAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default);

    Task<PagedResult<MemoryItemDto>> QueryAsync(MemoryQuery query, CancellationToken cancellationToken = default);

    Task<MemoryItemDto?> GetAsync(MemoryLevel level, Guid id, CancellationToken cancellationToken = default);

    Task<MemoryItemDto?> UpdateAsync(MemoryLevel level, Guid id, SaveMemoryRequest request, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(MemoryLevel level, Guid id, CancellationToken cancellationToken = default);

    Task<bool> PromoteAsync(Guid id, CancellationToken cancellationToken = default);

    // Moves short memories older than the short-term window into the database. Returns the number moved.
    Task<int> ConsolidateAsync(CancellationToken cancellationToken = default);

    Task<MemoryStatsDto> GetStatsAsync(CancellationToken cancellationToken = default);
}
