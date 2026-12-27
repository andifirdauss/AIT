using System.Collections.Concurrent;
using System.Threading.Channels;
using AIThread.Common.DTOs;
using AIThread.Common.IO;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery(IDbContextFactory<AIThreadDbContext> factory, RepositoryRegistry registry,
    LongMemoryStore store, IEventBus events, ILogger<RepositoryDiscovery> log, string? directory = null,
    MemoryReplicaPaths? paths = null) : IRepositoryDiscovery
{
    private readonly string _dir = directory ?? paths?.DiscoveryDirectory ?? Path.Combine(AppStorage.Root, "repository-discovery");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, byte> _waiting = new();
    private static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;
    private sealed record Node(Guid Id, string Key, string Name, string Root);
    private sealed record Choice(IntegrationHint Hint, string Status, Guid? Target = null, string? Key = null,
        string? Root = null, bool Context = false, string? Store = null);
    private sealed class State
    {
        public Dictionary<Guid, Entry> Entries { get; set; } = [];
        public List<string> Workspaces { get; set; } = [];
    }
    private sealed class Entry(Node owner)
    {
        public Node Owner { get; } = owner;
        public IntegrationProfile? Profile { get; set; }
        public List<Choice> Choices { get; set; } = [];
        [System.Text.Json.Serialization.JsonIgnore]
        public TeamIntegration[] Team { get; set; } = [];
        public DateTime SnoozeUntil { get; set; }
        public bool Dirty { get; set; }
    }
}
