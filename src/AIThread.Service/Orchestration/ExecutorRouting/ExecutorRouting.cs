using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting(IDbContextFactory<AIThreadDbContext> dbFactory, INodeService nodes,
    ISettingService settings, IModelHealth health, INodeConcurrencyLimiter limiter, IActivityLogService activity,
    ILogger<ExecutorRouting> logger, TimeProvider clock) : IExecutorRouting
{
    private const int Days = 30;
    private const int HistoryLimit = 200;
    private const int MinimumSamples = 8;
    private const int AdvantagePoints = 15;
}
