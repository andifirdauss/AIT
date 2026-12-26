using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Memory;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    private async Task<IReadOnlyList<MemoryItemDto>> LessonsAsync(LocalProjects projects, ProjectScope scope, IReadOnlyList<MemoryIndexEntry> entries,
        MemorySearch search, CancellationToken cancellationToken)
    {
        if (scope.Key is null || !entries.Any(e => e.Kind == MemoryKind.Lesson)) return [];
        var match = new LessonMatch(search.Text ?? string.Empty, search.Modules);
        var candidates = entries.Where(e => e.Kind == MemoryKind.Lesson && e.Type == MemoryType.Project && e.SourceThreadId.HasValue && e.Labeled)
            .Select(e => (Entry: e, Score: match.Score(e.Module!, e.Keywords))).Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenByDescending(x => x.Entry.CreatedAt)
            .Take(12).Select(x => x.Entry).ToList();
        if (candidates.Count == 0) return [];
        var here = await WithGitAsync(scope, candidates, cancellationToken);
        // Each lesson starts its keyword list with the stable test number. Prefer the latest repair per test.
        var ids = here.Where(e => e.GitNote is null).DistinctBy(e => e.Keywords?.FirstOrDefault() ?? e.Id.ToString(), StringComparer.OrdinalIgnoreCase)
            .Take(3).Select(e => e.Id).ToList();
        if (ids.Count == 0) return [];
        try
        {
            // Lessons live in long memory only. Recheck ownership on the detail read in case of a rekey.
            await using var db = await longStore.CreateAsync(cancellationToken);
            var query = db.LongMemories.Where(m => ids.Contains(m.Id) && m.ProjectKey == scope.Key && m.Type == MemoryType.Project
                && m.Kind == MemoryKind.Lesson && m.SourceThreadId != null && m.ReviewReason == null && m.Module != null && m.LabelVersion != null);
            var rows = await query.AsNoTracking().ToListAsync(cancellationToken);
            if (rows.Count > 0) await query.ExecuteUpdateAsync(s => s.SetProperty(m => m.HitCount, m => m.HitCount + 1)
                .SetProperty(m => m.LastAccessedAt, DateTime.UtcNow), cancellationToken);
            return rows.OrderBy(m => ids.IndexOf(m.Id)).Select(m => ToDto(m, projects)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LongStoreFailed(ex, "Could not read regression lessons");
            return [];
        }
    }
}
