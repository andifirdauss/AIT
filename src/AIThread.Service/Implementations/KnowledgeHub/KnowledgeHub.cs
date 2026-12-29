using System.Collections.Concurrent;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Desktop;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

// Only machine-local consent grants desktop access. A repository file cannot opt a project in.
public sealed partial class KnowledgeHub(IDbContextFactory<AIThreadDbContext> factory, IMemoryService memory,
    LongMemoryStore longStore, IBusinessMemoryService wiki, ISecretGuard secrets, IEventBus events, TimeProvider clock, ILogger<KnowledgeHub> logger,
    IProjectDatabaseService projectDatabases, IDatabaseQueryService databaseQueries,
    string? stateDirectory = null, DesktopPaths? desktopPaths = null, IRepositoryDiscovery? discovery = null,
    ILearningPolicyStore? learning = null) : IKnowledgeHub
{
    private readonly string _directory = stateDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIThread", "knowledge-hub");
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    private readonly ConcurrentDictionary<Guid, (Guid Revision, string Root, string Key)> _applied = new();
    private readonly SemaphoreSlim _policyGate = new(1, 1);
    private Guid _reconciledDisabled;
    private sealed record Policy(Guid Revision, bool Enabled, HubEnableRequest Options, int Port, string[]? DatabaseClients = null)
    {
        public bool HasAccess => Enabled || DatabaseClients is { Length: > 0 };
    }
    private static readonly Policy Unconfigured = new(Guid.Empty, false, new HubEnableRequest(), 0);
    private readonly ConcurrentDictionary<Guid, PreparedContext> _prepared = new();
    private sealed record PreparedContext(DateTime At, string Text, string Language, Security.SecretPolicy Policy);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
    private static readonly TimeSpan Burst = TimeSpan.FromMinutes(2);
    private const int MaxFiles = 40;
    private const int MaxQueue = 200;

    private sealed class State
    {
        public bool Enabled { get; set; }
        public Guid PolicyRevision { get; set; }
        public string Key { get; set; } = "";
        public string Root { get; set; } = "";
        public int Port { get; set; }
        public HubEnableRequest Options { get; set; } = new();
        public bool CursorLinked { get; set; }
        public bool ClaudeLinked { get; set; }
        public bool CodexLinked { get; set; }
        public bool AntigravityLinked { get; set; }
        public string[] CliLinked { get; set; } = [];
        public string[] Warnings { get; set; } = [];
        public List<HubChangeDto> Changes { get; set; } = [];
        public List<HubReportDto> Reports { get; set; } = [];
        public DateTime? LastActivityAt { get; set; }
        public DateTime? LastPreparedAt { get; set; }
        public string? LastActivity { get; set; }
        public DateTime? LastNotice { get; set; }
        public string? LastKind { get; set; }
        public string? BridgeWarning { get; set; }
        public Dictionary<string, string> Exports { get; set; } = [];
        public List<HubActivityDto> Activities { get; set; } = [];
        public List<ObservedRequest> Requests { get; set; } = [];
    }

    private sealed record ObservedRequest(string Client, string Operation, DateTime At, long Milliseconds);

    private sealed record Session(Project Project, State State, string Path);
}
