using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Service.Models;

namespace AIThread.Service.Interfaces;

public interface IExecutorRouting
{
    Task<ExecutorRoutingReportDto> GetAsync(Guid? projectId = null, CancellationToken cancellationToken = default);
    Task SetModeAsync(string mode, CancellationToken cancellationToken = default);
    Task<ExecutorRoutingSnapshot> PrepareAsync(Guid? projectId, IReadOnlyList<AiNode> executors, RuntimeSettings settings,
        bool automaticScheduling, CancellationToken cancellationToken);
}
