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

namespace AIThread.Service.Implementations;

// Only the machine-local state file grants desktop access. No repository file can opt a project in.
public sealed partial class KnowledgeHub(IDbContextFactory<AIThreadDbContext> factory, IMemoryService memory,
    LongMemoryStore longStore, IBusinessMemoryService wiki, ISecretGuard secrets, IEventBus events, TimeProvider clock,
    string? stateDirectory = null, DesktopPaths? desktopPaths = null) : IKnowledgeHub
{
    private readonly string _directory = stateDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIThread", "knowledge-hub");
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
    private static readonly TimeSpan Burst = TimeSpan.FromMinutes(2);
    private const int MaxFiles = 40;
    private const int MaxQueue = 200;

    private sealed class State
    {
        public bool Enabled { get; set; }
        public string Key { get; set; } = "";
        public string Root { get; set; } = "";
        public int Port { get; set; }
        public HubEnableRequest Options { get; set; } = new();
        public bool CursorLinked { get; set; }
        public bool ClaudeLinked { get; set; }
        public bool CodexLinked { get; set; }
        public string[] Warnings { get; set; } = [];
        public List<HubChangeDto> Changes { get; set; } = [];
        public List<HubReportDto> Reports { get; set; } = [];
        public DateTime? LastActivityAt { get; set; }
        public string? LastActivity { get; set; }
        public DateTime? LastNotice { get; set; }
        public string? LastKind { get; set; }
        public string? BridgeWarning { get; set; }
        public Dictionary<string, string> Exports { get; set; } = [];
    }

    private sealed record Session(Project Project, State State, string Path);
}
