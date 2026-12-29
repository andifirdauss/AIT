using AIThread.Common.DTOs;
using AIThread.Service.Orchestration;

namespace AIThread.Service.Implementations;

public sealed partial class NodeBenchmarkService
{
    public Task<WorkflowLiveDto> CompareLiveAsync(WorkflowLiveRequest request, CancellationToken cancellationToken) =>
        WorkflowLiveComparison.RunAsync(dbFactory, nodes, router, limiter, secrets, request, cancellationToken);
}
