using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.IO;
using AIThread.Service.Interfaces;
using AIThread.Common.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService(INodeService nodes, ISettingService settings, ISkillPaths paths,
    ISecretGuard secrets, INineRouterService router, INodeConcurrencyLimiter limiter, IDataProtectionProvider protection,
    TimeProvider clock, IOptions<AIThreadOptions> options) : IPromptInspectorService
{
    private const int MaxRevisions = 32;
    private const int MaxNodes = 128;
    private const int MaxInstructions = 8000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _file = string.IsNullOrWhiteSpace(options.Value.PromptRevisionsPath)
        ? Path.Combine(AppStorage.Root, "prompt-revisions.dat")
        : Path.GetFullPath(options.Value.PromptRevisionsPath);
    private readonly IDataProtector _protector = protection.CreateProtector("AIT.PromptInspector.Revisions.v1");
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _comparison = new(1, 1);
    private Dictionary<Guid, NodeRevisions>? _saved;

    private sealed record NodeRevisions(Guid? Active, IReadOnlyList<PromptRevisionDto> Revisions);
    private static readonly NodeRevisions Empty = new(null, []);

    // Reading a damaged store throws inside the lock, so it is never silently treated as permission to reactivate the node's own instructions.
    private NodeRevisions Snapshot(Guid nodeId)
    {
        lock (_gate) return Read().GetValueOrDefault(nodeId, Empty);
    }
}
