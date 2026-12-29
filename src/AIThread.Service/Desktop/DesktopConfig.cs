using System.Text.Json;
using System.Text.Json.Nodes;
using AIThread.Common.Localization;
using AIThread.Service.Implementations.Cli;
using AIThread.Service.Models;

namespace AIThread.Service.Desktop;

internal enum DesktopPart { CursorMcp, CursorHook, CursorRule, ClaudeMcp, CodexMcp, AntigravityMcp, ClaudeCodeMcp, GeminiMcp, OpenCodeMcp, QwenMcp, OhMyPiMcp }

// A name or command alone is not proof of ownership. Keep the exact installed fragment and the
// pre-link file, so unlink can restore its formatting without reverting subsequent unrelated edits.
internal sealed record DesktopRegistration(string? Original, JsonNode Installed);

internal static class DesktopConfig
{
    public static string? Merge(DesktopPart part, Guid projectId, string? current, DesktopRegistration? prior, JsonNode? next)
    {
        if (part == DesktopPart.CursorRule)
        {
            if (current != prior?.Installed.GetValue<string>()) throw Conflict();
            return next?.GetValue<string>();
        }

        if (part == DesktopPart.CodexMcp)
            return CodexMcpConfig.Merge($"ait-{projectId:N}", current, prior, next);

        var root = Parse(current);
        var original = next == null ? Parse(prior?.Original) : null;
        if (part == DesktopPart.CursorHook)
            Hook(root, original, projectId, prior?.Installed, next);
        else
            Mcp(part, root, original, $"ait-{projectId:N}", prior?.Installed, next);

        if (next == null && JsonNode.DeepEquals(root, original)) return prior?.Original;
        if (JsonNode.DeepEquals(next, prior?.Installed)) return current;
        return JsonConfigFile.Write(root);
    }

    internal static bool HasServer(string text, string name, JsonNode expected, DesktopPart part)
    {
        var root = Parse(text);
        var node = part == DesktopPart.OpenCodeMcp ? (root["mcp"] as JsonObject)?["servers"] : root["mcpServers"];
        return node is JsonObject servers && JsonNode.DeepEquals(servers[name], expected);
    }

    private static void Mcp(DesktopPart part, JsonObject root, JsonObject? original, string name, JsonNode? previous, JsonNode? next)
    {
        var openCode = part == DesktopPart.OpenCodeMcp;
        var key = openCode ? "servers" : "mcpServers";
        var parent = openCode ? Section(root, "mcp") : root;
        var originalParent = openCode ? original?["mcp"] as JsonObject : original;
        // OpenCode 1.x stores server entries directly under `mcp`. Do not mix formats.
        if (openCode && !parent.ContainsKey(key) && parent.Any(entry => entry.Value is JsonObject)) throw Conflict();
        var servers = Section(parent, key);
        if (servers.TryGetPropertyValue(name, out var existing) != (previous != null) ||
            !JsonNode.DeepEquals(existing, previous)) throw Conflict();
        if (next != null) servers[name] = next;
        else
        {
            servers.Remove(name);
            if (servers.Count == 0 && originalParent?.ContainsKey(key) != true) parent.Remove(key);
            if (openCode && parent.Count == 0 && !original!.ContainsKey("mcp")) root.Remove("mcp");
        }
    }

    private static void Hook(JsonObject root, JsonObject? original, Guid projectId, JsonNode? previous, JsonNode? next)
    {
        const string key = "beforeSubmitPrompt";
        // Do not activate pre-existing hooks of an unknown version by assigning them version 1.
        if (root.Count == 0 && previous == null) root["version"] = 1;
        if (!JsonNode.DeepEquals(root["version"], JsonValue.Create(1))) throw Conflict();
        var hooks = Section(root, "hooks");
        if (!hooks.ContainsKey(key)) hooks[key] = new JsonArray();
        var list = hooks[key] as JsonArray ?? throw Conflict();
        var index = -1;
        var id = projectId.ToString();
        for (var i = 0; i < list.Count; i++)
        {
            var command = JsonConfigFile.GetString(JsonConfigFile.At(list[i], "command"));
            if (command == null || !command.Contains("desktop-prompt", StringComparison.OrdinalIgnoreCase) ||
                !command.Contains(id, StringComparison.OrdinalIgnoreCase)) continue;
            if (index != -1 || !JsonNode.DeepEquals(list[i], previous)) throw Conflict();
            index = i;
        }
        if (previous != null && index == -1) throw Conflict();
        if (next != null)
        {
            if (index == -1) list.Add(next);
            else list[index] = next;
            return;
        }
        list.RemoveAt(index);
        if (list.Count == 0 && (original!["hooks"] as JsonObject)?.ContainsKey(key) != true) hooks.Remove(key);
        if (hooks.Count == 0 && !original!.ContainsKey("hooks")) root.Remove("hooks");
        if (!original!.ContainsKey("version") && hooks.Count == 0) root.Remove("version");
    }

    private static JsonObject Section(JsonObject root, string key)
    {
        if (!root.ContainsKey(key)) root[key] = new JsonObject();
        return root[key] as JsonObject ?? throw Conflict();
    }

    private static JsonObject Parse(string? text) => string.IsNullOrWhiteSpace(text) ? new JsonObject() :
        JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
        ?? throw Conflict();

    private static AppValidationException Conflict() => new(Lang.T(
        "Konfigurasi sudah ada atau telah diedit. AIT mempertahankannya. Periksa entri ini secara manual.",
        "The configuration already exists or was edited. AIT preserved it. Review this entry manually."));
}
