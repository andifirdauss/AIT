using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Memory;
using AIThread.Service.Memory;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    // Tujuan: mencari memori yang terlihat dalam scope project serta halaman bisnis terkait.
    // Proses: memuat indeks lokal dan bisnis, lalu meneruskan ranking ke pencarian internal.
    public async Task<IReadOnlyList<MemoryIndexEntry>> SearchAsync(MemorySearch search, CancellationToken cancellationToken = default)
    {
        var scope = (await LocalProjectsAsync(cancellationToken)).Find(search.ProjectId);
        var entries = await VisibleIndexAsync(scope, cancellationToken);
        var business = await BusinessIndexAsync(scope, cancellationToken);
        return await SearchAsync(search, scope, entries, business, cancellationToken);
    }

    private async Task<IReadOnlyList<MemoryIndexEntry>> SearchAsync(MemorySearch search, ProjectScope? scope,
        IReadOnlyList<MemoryIndexEntry> entries, IReadOnlyList<MemoryIndexEntry> business, CancellationToken cancellationToken)
    {
        var take = Math.Max(1, search.Take);
        if (search.Kind == MemoryKind.Lesson)
        {
            entries = entries.Where(e => e.Kind == MemoryKind.Lesson && e.Type == MemoryType.Project && e.SourceThreadId.HasValue).ToList();
            business = [];
        }
        var tokens = MemoryLabels.Tokens(string.Join(' ', (search.Keywords ?? []).Append(search.Text ?? string.Empty)));
        var modules = await WantedModulesAsync(scope, search, tokens, cancellationToken);

        // Business pages and unlabeled memory get their own share, so neither crowds the labeled memory out.
        var pages = MemoryRanker.RankPages(business, modules, tokens, Math.Min(8, Math.Max(1, take / 3)));
        var unlabeledShare = entries.Any(e => !e.Labeled) ? Math.Max(3, take / 4) : 0;
        // Git is asked only about the best candidates (twice what is shown): memory whose change was thrown away drops out,
        // memory whose change is not in this branch comes after the rest (OrderBy keeps the ranking otherwise).
        var labeledTake = take - pages.Count - Math.Min(unlabeledShare, 3);
        var labeled = (await WithGitAsync(scope, MemoryRanker.RankLabeled(entries, modules, search.Layer, search.Kind, tokens, labeledTake * 2), cancellationToken))
            .OrderBy(e => e.GitNote is null ? 0 : 1)
            .Take(Math.Max(0, labeledTake))
            .ToList();
        var unlabeledTake = Math.Min(unlabeledShare, take - pages.Count - labeled.Count);
        var unlabeled = (await WithGitAsync(scope, MemoryRanker.RankUnlabeled(entries, tokens, unlabeledTake * 2), cancellationToken))
            .OrderBy(e => e.GitNote is null ? 0 : 1)
            .Take(Math.Max(0, unlabeledTake))
            .ToList();
        return pages.Concat(labeled).Concat(unlabeled).Take(take).ToList();
    }
}
