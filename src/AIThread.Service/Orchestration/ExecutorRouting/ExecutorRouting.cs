using AIThread.Common.DTOs;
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
    private const int HalfLifeDays = 14;

    private sealed record Sample(Guid Thread, ExecutorTaskSampleDto Task, double Weight,
        bool Rollback, ExecutorProfileDto? Profile = null, int? Tokens = null);

    private readonly record struct Verdict(int Passed, int Total, double Rate, double Low, double High);
}
