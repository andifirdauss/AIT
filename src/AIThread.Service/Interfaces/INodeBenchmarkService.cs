using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

// Synthetic model estimates and recorded planner timings from real threads.
public interface INodeBenchmarkService
{
    Task<NodeBenchmarkDto> RunAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PlannerBenchmarkThreadDto>> GetPlannerThreadsAsync(CancellationToken cancellationToken = default);
    Task<ChangeBenchmarkDto> GetChangesAsync(CancellationToken cancellationToken = default);
    Task<WorkflowReplayDto> ReplayAsync(Guid threadId, int slots, CancellationToken cancellationToken = default);
    Task<WorkflowLiveDto> CompareLiveAsync(WorkflowLiveRequest request, CancellationToken cancellationToken = default);
}
