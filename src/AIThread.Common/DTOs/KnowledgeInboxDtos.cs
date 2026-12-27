namespace AIThread.Common.DTOs;

public sealed record KnowledgeSummaryDto(int ProjectCount, int DraftCount, int TotalCount, int AutomaticCount,
    int UnchangedCount, int PendingCount)
{
    public static KnowledgeSummaryDto From(IReadOnlyList<RepoMemoryStatusDto> statuses)
    {
        int drafts = 0, total = 0, automatic = 0, unchanged = 0, pending = 0;
        foreach (var status in statuses)
        {
            total += status.Findings.Count;
            automatic += status.AutomaticCount;
            unchanged += status.UnchangedCount;
            if (!status.HasDraft) continue;
            drafts++;
            pending += status.PendingCount;
        }
        return new(statuses.Count, drafts, total, automatic, unchanged, pending);
    }
}

public sealed record KnowledgeInboxModuleDto(string Module, int PendingCount, string Example, string? Reason);
public sealed record KnowledgeInboxProjectDto(Guid ProjectId, string ProjectName, bool HasDraft,
    IReadOnlyList<KnowledgeInboxModuleDto> Modules);

public sealed record KnowledgeInboxDto(KnowledgeSummaryDto Summary, IReadOnlyList<KnowledgeInboxProjectDto> Projects)
{
    public static KnowledgeInboxDto From(IReadOnlyList<RepoMemoryStatusDto> statuses) => new(
        KnowledgeSummaryDto.From(statuses), statuses.Select(status => new KnowledgeInboxProjectDto(
            status.ProjectId, status.ProjectName, status.HasDraft,
            status.HasDraft ? status.Findings.Where(f => f.State is "pending" or "edit")
                .GroupBy(f => f.Module, StringComparer.OrdinalIgnoreCase)
                .Select(group => new KnowledgeInboxModuleDto(group.Key, group.Count(), group.First().Text, group.First().Reason))
                .ToArray() : [])).ToArray());
}
