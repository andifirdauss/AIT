using System.Collections.Concurrent;
using System.Threading.Channels;
using AIThread.Common.DTOs;
using AIThread.Common.IO;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery(IDbContextFactory<AIThreadDbContext> factory, RepositoryRegistry registry,
    LongMemoryStore store, IEventBus events, ILogger<RepositoryDiscovery> log, string? directory = null,
    MemoryReplicaPaths? paths = null, IIntegrationAdvisor? advisor = null, ISidebarActivity? sidebar = null,
    TimeProvider? clock = null) : IRepositoryDiscovery
{
    private readonly string _dir = directory ?? paths?.DiscoveryDirectory ?? Path.Combine(AppStorage.Root, "repository-discovery");
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, byte> _waiting = new();
    private static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;
    private readonly Channel<AnalysisJob> _jobs = Channel.CreateUnbounded<AnalysisJob>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<Guid, AnalysisJob> _running = [];
    private readonly HashSet<Guid> _failures = [];
    private static AppValidationException Stale => new(Lang.T(
        "Bukti atau pilihan sudah berubah. Pindai dan tinjau kembali sebelum mengonfirmasi.",
        "The evidence or selection has changed. Rescan and review it before confirming."));
    private sealed record AnalysisJob(Guid Id, DiscoveryAnalysisRequest? Request, CancellationTokenSource Stop)
    {
        public volatile bool Again;
        public bool Rescan { get; init; }
    }
    private sealed record Review(Guid SourceId, string Name, string Fingerprint, IntegrationAdvice? Advice);
    private sealed record WatchTarget(Guid Id, string Root);
    private volatile WatchTarget[] _targets = [];
    private sealed record Node(Guid Id, string Key, string Name, string Root);
    private sealed record Choice(IntegrationHint Hint, string Status, Guid? Target = null, string? Key = null,
        string? Root = null, bool Context = false, string? Store = null);
    private sealed class State
    {
        public Dictionary<Guid, Entry> Entries { get; set; } = [];
        public List<string> Workspaces { get; set; } = [];
        public DateOnly? ReminderDismissedOn { get; set; }
    }
    private sealed class Entry(Node owner)
    {
        public Node Owner { get; set; } = owner;
        public IntegrationProfile? Profile { get; set; }
        public List<Choice> Choices { get; set; } = [];
        public DiscoveryPreferences Preferences { get; set; } = new();
        public List<Review> Reviews { get; set; } = [];
        [System.Text.Json.Serialization.JsonIgnore]
        public TeamIntegration[] Team { get; set; } = [];
        public bool Dirty { get; set; }
    }
}
