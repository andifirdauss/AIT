using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ThreadService
{
    // One bounded read on explicit history only. No future threads when reopening an older result.
    private static async Task<IReadOnlyList<string>> ProgressPatternsAsync(AIThreadDbContext db, Guid project, Guid id,
        DateTime created, ThreadBenchmarkDto current, CancellationToken cancellationToken)
    {
        var cutoff = created.AddDays(-30);
        var history = db.Threads.AsNoTracking().Where(t => t.ProjectId == project && t.Id != id && t.RetryCount == 0
                && t.Status == ThreadStatus.Completed && t.RolledBackAt == null && t.CreatedAt >= cutoff && t.CreatedAt <= created && t.CompletedAt <= created
                && t.BenchmarkJson != null && t.TotalMs > 0)
            .OrderByDescending(t => t.CompletedAt).ThenByDescending(t => t.Id).Take(40)
            .Select(t => new { t.BenchmarkJson, t.TotalMs }).AsAsyncEnumerable();
        var samples = new List<ThreadBenchmarkDto> { current };
        await foreach (var row in history.WithCancellation(cancellationToken))
        {
            if (ThreadBenchmark.Read(row.BenchmarkJson) is { } prior && prior.AnswerMs == row.TotalMs
                && prior.Kind == current.Kind && prior.Workflow?.Path == current.Workflow?.Path
                && Size(prior.Tasks) == Size(current.Tasks)) samples.Add(prior);
            if (samples.Count == 20) break;
        }
        return ProgressPatterns.Describe(samples);

        static int Size(int tasks) => tasks switch { 0 => 0, 1 => 1, <= 5 => 2, _ => 3 };
    }
}
