using AIThread.Common.Entities;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

// unitTests: the store of the unit test catalog, for the warning that its failures go without a tester's triage.
public sealed partial class NodeService(
    IDbContextFactory<AIThreadDbContext> dbFactory,
    INineRouterService router,
    ISettingService settings,
    IEventBus eventBus,
    IActivityLogService activityLog,
    LongMemoryStore unitTests) : INodeService
{
    public const int MaxSkillsPerNode = 10;

    // One server owns the database. Serialize membership edits with node edits and selection snapshots.
    private readonly SemaphoreSlim _configuration = new(1, 1);
    private readonly AsyncLocal<Lazy<Task<List<AiNode>>>?> _turn = new();

    private sealed record Selection(Dictionary<Guid, int> Priorities, List<Skill> Skills);

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private sealed class Turn(AsyncLocal<Lazy<Task<List<AiNode>>>?> slot, Lazy<Task<List<AiNode>>>? previous) : IDisposable
    {
        public void Dispose() => slot.Value = previous;
    }
}
