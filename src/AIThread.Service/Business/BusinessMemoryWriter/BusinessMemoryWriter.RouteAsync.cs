using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIThread.Common.Entities;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Skills;

namespace AIThread.Service.Business;

public sealed partial class BusinessMemoryWriter
{
    // Only an explicit empty pages array means no business changes. Null rejects the entire batch.
    private async Task<List<PageTarget>?> RouteAsync(
        string model, string projectName, IReadOnlyList<BusinessPage> existing, IReadOnlyDictionary<string, ThreadDigest> threads, CancellationToken cancellationToken)
    {
        var input = new StringBuilder();
        input.Append("# Project\n").Append(projectName).Append("\n\n# Existing pages\n");
        if (existing.Count == 0) input.Append("(none)\n");
        foreach (var page in existing.OrderBy(p => p.Module).ThenBy(p => p.Title))
            input.Append($"- id {page.Id} · {page.Module} — {page.Title}{(page.AutoUpdate ? string.Empty : " · locked")}: {page.Summary}\n");
        input.Append("\n# Finished threads\n");
        foreach (var (label, thread) in threads) input.Append($"## {label}\n{thread.Text}\n");

        var reply = await router.ChatAsync(new ChatCompletionRequest
        {
            Model = model,
            Messages = [ChatMessages.System(AgentPrompts.BusinessRouter), ChatMessages.User(input.ToString())],
            Temperature = 0.1,
            MaxTokens = RouterMaxTokens
        }, cancellationToken: cancellationToken);

        JsonNode? json;
        try
        {
            json = JsonNode.Parse(reply.Content, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return null;
        }
        if (json is not JsonObject root || root["pages"] is not JsonArray routes) return null;

        var targets = new List<PageTarget>(routes.Count);
        foreach (var item in routes)
        {
            if (item is not JsonObject route || !route.TryGetPropertyValue("id", out var id)
                || SkillAi.Text(route["module"]) is not { } module || SkillAi.Text(route["title"]) is not { } title
                || route["threads"] is not JsonArray { Count: > 0 } labels) return null;

            BusinessPage? page = null;
            if (id is not null)
            {
                if (!Guid.TryParse(SkillAi.Text(id), out var pageId)) return null;
                page = existing.FirstOrDefault(p => p.Id == pageId);
                if (page is null) return null;
            }

            var sources = new List<ThreadDigest>(labels.Count);
            foreach (var label in labels)
            {
                if (SkillAi.Text(label) is not { } key || !threads.TryGetValue(key, out var source)) return null;
                if (source.Evidence is not { RolledBack: true } && !sources.Contains(source)) sources.Add(source);
            }
            if (sources.Count > 0) targets.Add(new PageTarget(page, module, title, sources));
        }
        return targets;
    }
}
