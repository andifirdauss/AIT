using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<PlannerToolOutcome> ReadMemoryAsync(JsonObject args, ProjectContext project, HashSet<Guid> memoriesRead,
        InvestigationLog investigation, CancellationToken cancellationToken)
    {
        string? environment = null;
        if (args["environment"] is { } value
            && (value is not JsonValue text || !text.TryGetValue(out environment)))
            return MemoryReadError(investigation, WikiReadFailure.InvalidEnvironment, "Error: environment must be a string or null.");

        var ids = (args["ids"] as JsonArray ?? [])
            .Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var id) ? (Guid?)id : null)
            .OfType<Guid>().Distinct().Take(50).ToList();
        if (ids.Count == 0)
            return MemoryReadError(investigation, WikiReadFailure.MissingIds, "Error: provide valid memory page ids.");
        if (!string.IsNullOrWhiteSpace(environment))
            return await ReadEnvironmentWikiAsync(project.ProjectId, environment.Trim(), ids, memoriesRead, investigation, cancellationToken);

        var memories = (await memoryService.GetManyAsync(ids, cancellationToken)).Where(m => m.Type == MemoryType.Business
            ? !string.IsNullOrEmpty(project.Key) && m.ProjectKey == project.Key
            : m.Kind != MemoryKind.Lesson || (m.Type == MemoryType.Project && !string.IsNullOrEmpty(project.Key) && m.ProjectKey == project.Key)).ToList();
        if (memories.Count < ids.Count) investigation.RecordWikiFailure(WikiReadFailure.NoReadableMemory);
        if (memories.Count == 0) return new PlannerToolOutcome("No memories found for those ids.", null);

        foreach (var m in memories)
            if (m.Type == MemoryType.Business && m.BusinessPageVersion is { } version)
                investigation.RecordWikiRead(new WikiRead(m.Id, secrets.Redact(m.Label), version));
        lock (memoriesRead) memoriesRead.UnionWith(memories.Select(m => m.Id));
        return new PlannerToolOutcome(string.Join("\n\n", memories.Select(m => m.Type == MemoryType.Business
            ? $"### {m.Label} ({m.Type}, {m.Level}) — working wiki, not a release record ({m.Id}, v{m.BusinessPageVersion})\n{m.Description}"
            : $"### {m.Label} ({m.Type}, {m.Level})\n{m.Description}")), null);
    }
}
