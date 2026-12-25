using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeBenchmarkService
{
    public async Task<IReadOnlyList<PlannerBenchmarkThreadDto>> GetPlannerThreadsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Threads
            .Where(t => (t.Status == ThreadStatus.Completed || t.Status == ThreadStatus.Failed || t.Status == ThreadStatus.Cancelled)
                && t.CompletedAt != null && t.PlanJson != null && t.PlannerModel != null
                && t.PlanningMs != null && t.PlanningModelMs != null && t.PlanningToolMs != null && t.PlanningQueueMs != null)
            .OrderByDescending(t => t.CompletedAt).ThenByDescending(t => t.Id)
            .Take(10)
            .Select(t => new PlannerBenchmarkThreadDto(t.Id, t.CompletedAt!.Value, t.Status, t.PlannerModel!,
                t.PlannerSteps, t.PlannerTokens, t.PlanningMs!.Value, t.PlanningModelMs!.Value,
                t.PlanningToolMs!.Value, t.PlanningQueueMs!.Value, t.TotalMs, ThreadBenchmark.Read(t.BenchmarkJson)))
            .ToListAsync(cancellationToken);
    }
}
