using AIThread.Common.DTOs;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ThreadService
{
    public async Task<ThreadDetailDto?> GetDetailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var summary = await db.Threads.AsNoTracking().Where(t => t.Id == id).Select(SummaryProjection).FirstOrDefaultAsync(cancellationToken);
        if (summary is null) return null;

        var thread = await db.Threads.AsNoTracking().FirstAsync(t => t.Id == id, cancellationToken);
        var tasks = await db.ThreadTasks.AsNoTracking()
            .Where(t => t.ThreadRunId == id)
            .OrderBy(t => t.Order)
            .ToListAsync(cancellationToken);
        var files = await db.ThreadFileSnapshots.AsNoTracking()
            .Where(s => s.ThreadRunId == id)
            .OrderBy(s => s.FilePath)
            .Select(s => new
            {
                Git = new ThreadGitFileDto(s.FilePath, s.GitState, s.GitCommit, s.GitEdited),
                Changed = s.Removed ? s.Existed : s.AfterHash != null && s.AfterHash != s.OriginalHash
            })
            .ToListAsync(cancellationToken);

        var firstStarted = tasks.Min(t => t.FirstStartedAt ?? t.StartedAt);
        var timeToFirstTaskMs = firstStarted is { } started ? (long?)Math.Max(0, (started - thread.CreatedAt).TotalMilliseconds) : null;

        // Manual retries deliberately keep the original benchmark, not a running token breakdown.
        var usage = thread.RetryCount == 0 ? registry.TokenUsage(id) ?? ThreadBenchmark.Read(thread.BenchmarkJson)?.TokenUsage : null;
        var detail = new ThreadDetailDto(
            summary with { Prompt = thread.Prompt },
            RecoveryCheckpoint.PublicPlan(thread.PlanJson),
            thread.FinalResponse,
            thread.Error,
            thread.PlannerModel,
            thread.WrapperModel,
            thread.PlannerSteps,
            thread.PlannerTokens,
            thread.ExecutorTokens,
            thread.WrapperTokens,
            thread.PlanningMs,
            thread.WrappingMs,
            thread.WorkingDirectory,
            tasks.Select(ToTaskDto).ToList(),
            thread.ContextPack,
            thread.ReviewerModel,
            thread.ReviewerTokens,
            thread.VerificationMs,
            thread.VerificationJson,
            thread.PlannerCachedTokens,
            thread.RetryCount,
            thread.RolledBackAt,
            thread.ToolsNodeTokens,
            thread.TesterModel,
            thread.TesterTokens,
            thread.TestingMs,
            thread.TestingJson,
            thread.UnitTestMs,
            thread.UnitTestJson,
            ToGitDto(thread, files.Select(f => f.Git).ToArray()),
            thread.PlanningModelMs,
            thread.PlanningToolMs,
            thread.PlanningQueueMs,
            timeToFirstTaskMs,
            usage?.Input,
            usage?.Output,
            usage?.Cached);
        var enabled = (await settings.GetRuntimeAsync(cancellationToken)).StreamProgressToClient;
        return detail with { Progress = ThreadProgress.FromDetail(detail, registry.Progress(id), enabled, files.Count(f => f.Changed)) };
    }
}
