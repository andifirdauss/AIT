using System.Collections.Concurrent;
using System.Threading.Channels;
using AIThread.Common.DTOs;
using AIThread.Common.IO;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis(IMyTaskService tasks, IMyTaskCatalog catalog, IMemoryAi models,
    INodeCaller caller, ISecretGuard secrets, TimeProvider clock, ILogger<MyTaskAnalysis> logger,
    string? storageRoot = null, ISidebarActivity? sidebar = null) : IMyTaskAnalysis
{
    private readonly string settingsPath = Path.Combine(storageRoot ?? Path.Combine(AppStorage.Root, "my-tasks"), "analysis.json");
    private readonly SemaphoreSlim settingsLock = new(1);
    private readonly Channel<Job> jobs = Channel.CreateBounded<Job>(new BoundedChannelOptions(32) { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, MyTaskAnalysisState> pending = new();
    private sealed record Job(Guid Id, Guid[] AttachmentIds, string? FollowUpNotes);

    public MyTaskAnalysisSettings Settings => ReadSettings();
}
