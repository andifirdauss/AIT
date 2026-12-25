using AIThread.Common.Enums;
using AIThread.Common.Memory;
using AIThread.Data.Memory;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Memory;

public sealed partial class ModuleSummaryWriter
{
    // Exclude still-missing entries before the per-run module limit: they must not crowd out real work.
    private async Task<IReadOnlyList<Pending>> PendingAsync(ILongMemoryDb db, bool withFacts, CancellationToken cancellationToken)
    {
        var rows = await db.LongMemories.AsNoTracking()
            .Where(m => m.Type == MemoryType.Project && m.ProjectKey != null && m.Module != null && m.LabelVersion != null && m.ReviewReason == null && m.Kind != null)
            .Select(m => new { m.Id, m.ProjectKey, m.Module, m.ExtraModules, m.Kind, m.PromotedAt, m.SourceThreadId, m.SummaryReplayJson })
            .ToListAsync(cancellationToken);

        var watermarks = rows.Where(r => r.Kind == MemoryKind.Summary)
            .GroupBy(r => (r.ProjectKey!, r.Module!.ToLowerInvariant()))
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Watermark: g.Max(r => r.PromotedAt),
                Skipped: ReadReplay(g.Select(r => r.SummaryReplayJson)).Skipped));

        var pending = new Dictionary<(string, string), (string Module, int Changes, int Facts)>();
        void Add(string key, string module, bool change)
        {
            var id = (key, module.ToLowerInvariant());
            var (_, changes, facts) = pending.GetValueOrDefault(id, (module, 0, 0));
            pending[id] = change ? (module, changes + 1, facts) : (module, changes, facts + 1);
        }

        var candidates = new List<(string Key, string Module, Guid? Thread, DateTime PromotedAt)>();
        foreach (var row in rows)
        {
            if (row.Kind == MemoryKind.Change)
            {
                foreach (var module in MemoryLabels.AllModules(row.Module, MemoryLabels.SplitCsv(row.ExtraModules)))
                {
                    if (!watermarks.TryGetValue((row.ProjectKey!, module.ToLowerInvariant()), out var summary)
                        || row.PromotedAt > summary.Watermark || summary.Skipped.Contains(row.Id))
                        candidates.Add((row.ProjectKey!, module, row.SourceThreadId, row.PromotedAt));
                }
            }
            else if (withFacts && MemoryLabels.IsFact(row.Kind))
            {
                Add(row.ProjectKey!, row.Module!, change: false);
            }
        }
        var gone = await GoneThreadsAsync(candidates.Select(c => c.Thread), cancellationToken);
        var earliest = new Dictionary<(string, string), DateTime>();
        foreach (var candidate in candidates)
        {
            if (candidate.Thread is { } id && (gone is null || gone.Contains(id))) continue;
            Add(candidate.Key, candidate.Module, change: true);
            var key = (candidate.Key, candidate.Module.ToLowerInvariant());
            if (!earliest.TryGetValue(key, out var at) || candidate.PromotedAt < at) earliest[key] = candidate.PromotedAt;
        }

        // A summary written in another language by mistake is written again.
        var summaryTexts = await db.LongMemories.AsNoTracking()
            .Where(m => m.Type == MemoryType.Project && m.Kind == MemoryKind.Summary && m.ProjectKey != null && m.Module != null)
            .Select(m => new { m.ProjectKey, m.Module, m.Description })
            .ToListAsync(cancellationToken);
        foreach (var summary in summaryTexts.Where(s => TextLanguage.IsForeign(s.Description)))
            pending.TryAdd((summary.ProjectKey!, summary.Module!.ToLowerInvariant()), (summary.Module!, 0, 0));

        // Modules merged into one keep the summary of each: those are folded into one even without new entries.
        foreach (var group in rows.Where(r => r.Kind == MemoryKind.Summary).GroupBy(r => (r.ProjectKey!, r.Module!.ToLowerInvariant())).Where(g => g.Count() > 1))
            pending.TryAdd(group.Key, (group.First().Module!, 0, 0));

        return pending
            .Select(p => new Pending(p.Key.Item1, p.Value.Module, p.Value.Changes, p.Value.Facts,
                watermarks.TryGetValue(p.Key, out var s) ? s.Count - 1 : 0, earliest.TryGetValue(p.Key, out var at) ? at : null))
            .OrderByDescending(p => p.Changes + p.Facts + p.ExtraSummaries)
            .ToList();
    }
}
