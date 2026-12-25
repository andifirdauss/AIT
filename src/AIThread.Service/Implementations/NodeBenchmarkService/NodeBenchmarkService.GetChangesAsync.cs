using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeBenchmarkService
{
    public async Task<ChangeBenchmarkDto> GetChangesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var recent = await db.Threads.AsNoTracking()
            .Where(t => t.CompletedAt != null && t.BenchmarkJson != null && t.PlanJson != null
                && (t.Status == ThreadStatus.Completed || t.Status == ThreadStatus.Failed || t.Status == ThreadStatus.RolledBack))
            .OrderByDescending(t => t.CompletedAt).ThenByDescending(t => t.Id).Take(200)
            .Select(t => new { t.Id, t.BenchmarkJson }).ToListAsync(cancellationToken);
        var samples = new List<(Guid Id, ThreadBenchmarkDto Sample)>();
        foreach (var row in recent)
            if (ThreadBenchmark.Read(row.BenchmarkJson) is { Tasks: > 0, AnswerMs: not null } sample)
                samples.Add((row.Id, sample));

        var comparisons = new List<ChangeComparisonDto>();
        var unmatched = samples.Count;
        foreach (var group in samples.Where(s => s.Sample.CaseKey is not null).GroupBy(s => (s.Sample.Kind, s.Sample.CaseKey)))
        {
            var configs = group.GroupBy(s => s.Sample.Configuration).ToList();
            if (configs.Count < 2) continue;
            unmatched -= group.Count();
            comparisons.Add(new ChangeComparisonDto(group.Key.Kind, group.Key.CaseKey!, configs.Select(config =>
            {
                var passed = config.Count(s => s.Sample.FirstPass == true);
                var inspected = config.Count(s => s.Sample.FirstPass.HasValue);
                var usage = config.SelectMany(s => s.Sample.Usage).GroupBy(r => (r.Role, r.Model))
                    .Select(g => new ModelUsageDto(g.Key.Role, g.Key.Model, g.Sum(r => r.Replies), g.Sum(r => r.Tokens),
                        g.Sum(r => r.CachedTokens), g.Sum(r => r.AnswerMs), g.Sum(r => r.QueueMs), g.Sum(r => r.Fallbacks),
                        g.Sum(r => r.Corrections))).ToList();
                return new ConfigurationResultDto(config.Key, passed, inspected, config.Count() - inspected,
                    config.Sum(s => s.Sample.FixRounds), config.Average(s => s.Sample.AnswerMs!.Value), usage, config.Select(s => s.Id).ToList());
            }).ToList()));
        }
        return new ChangeBenchmarkDto(samples.Count, unmatched, comparisons);
    }
}
