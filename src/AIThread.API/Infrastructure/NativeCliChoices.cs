using System.Text.Json;
using System.Text.Json.Nodes;
using AIThread.Service.Models;
using AIThread.Service.Proxy;
using Microsoft.AspNetCore.Http;

namespace AIThread.API.Infrastructure;

internal sealed record NativeToolUse(string Id, string Name, JsonObject Input)
{
    public object Block => new { type = "tool_use", id = Id, name = Name, input = Input };
}

internal static class NativeCliChoices
{
    private const string ToolIdPrefix = "toolu_ait_";
    private const string ResultPrefix = "AIT_CHOICE_V1:";
    private const string OmpTool = "ait_select";
    private const string OpenCodeTool = "question";

    internal sealed record Result(string Id, NativeChoiceClient? Client, NativeChoiceAnswer? Answer, JsonObject? Input = null);

    private static bool MatchesTool(string? name, NativeChoiceClient client) =>
        name == ToolName(client) || (client == NativeChoiceClient.OhMyPi && name == "_ait_select");

    public static NativeChoiceClient? Client(HttpRequest request, JsonObject body, string? sessionId)
    {
        if (sessionId is not { Length: > 0 and <= 100 }) return null;
        if (Header(request, "X-AIThread-Choice") is "opencode-v1" or "opencode-v2"
            && Header(request, ClaudeRequestInspector.SessionHeader) == sessionId) return NativeChoiceClient.OpenCode;
        // OMP's generic routing header may carry a cache-affinity key. Prefer the conversation identity.
        if (Text((body["metadata"] as JsonObject)?["aithread_choice"]) is "omp-v1" or "omp-v2"
            && !sessionId.Contains(":side:", StringComparison.Ordinal)
            && (Header(request, "x-claude-code-session-id") ?? Header(request, "x-session-id")) == sessionId)
            return NativeChoiceClient.OhMyPi;
        return null;
    }

    public static bool SupportsApproval(HttpRequest request, JsonObject body, NativeChoiceClient? client) => client switch
    {
        NativeChoiceClient.OhMyPi => Text((body["metadata"] as JsonObject)?["aithread_choice"]) == "omp-v2",
        NativeChoiceClient.OpenCode => Header(request, "X-AIThread-Choice") == "opencode-v2",
        _ => false
    };

    public static string? OfferedTool(JsonObject body, NativeChoiceClient? client)
    {
        if (client is null || body["tools"] is not JsonArray tools || body["output_format"] is not null
            || (body["output_config"] as JsonObject)?["format"] is not null
            || (body["tool_choice"] is not null && Text((body["tool_choice"] as JsonObject)?["type"]) != "auto"))
            return null;

        foreach (var tool in tools.OfType<JsonObject>())
        {
            if (Text(tool["name"]) is not { } name || !MatchesTool(name, client.Value)
                || (tool["input_schema"] as JsonObject)?["properties"] is not JsonObject properties) continue;

            if (client == NativeChoiceClient.OhMyPi
                ? properties.ContainsKey("question") && properties.ContainsKey("options") && properties.ContainsKey("language")
                : properties.ContainsKey("questions")) return name;
        }
        return null;
    }

    public static Result? ReadResult(JsonObject body)
    {
        if (body["messages"] is not JsonArray messages) return null;
        JsonArray? content = null;
        var index = messages.Count - 1;
        var current = true;
        for (; index >= 0; index--)
        {
            if (messages[index] is not JsonObject message) { current = false; continue; }
            var role = Text(message["role"]);
            if (role == "system") continue;
            if (role == "user") { content = message["content"] as JsonArray; break; }
            current = false;
        }
        if (content is null) return null;

        JsonObject? result = null;
        string? id = null;
        var mixed = false;
        foreach (var block in content)
        {
            if (block is JsonObject item && Text(item["type"]) == "tool_result" && Text(item["tool_use_id"]) is { } candidate
                && candidate.StartsWith(ToolIdPrefix, StringComparison.Ordinal) && result is null)
            {
                result = item;
                id = candidate;
            }
            else if (block is not JsonObject text || Text(text["type"]) != "text" || Text(text["text"]) is not { } value
                || !string.IsNullOrWhiteSpace(ClaudeRequestInspector.StripReminders(value))) mixed = true;
        }
        if (id is null) return null;
        if (!current || mixed || id.Length != ToolIdPrefix.Length + 32 || !Guid.TryParseExact(id.AsSpan(ToolIdPrefix.Length), "N", out _))
            return new(id, null, null);

        for (index--; index >= 0; index--)
        {
            if (messages[index] is not JsonObject message) break;
            var role = Text(message["role"]);
            if (role == "system") continue;
            if (role != "assistant" || message["content"] is not JsonArray preceding) break;
            NativeChoiceClient? client = null;
            JsonObject? input = null;
            foreach (var call in preceding.OfType<JsonObject>())
            {
                if (Text(call["type"]) != "tool_use") continue;
                if (client is not null || Text(call["id"]) != id) return new(id, null, null);
                input = call["input"] as JsonObject;
                client = Text(call["name"]) switch
                {
                    OmpTool or "_ait_select" => NativeChoiceClient.OhMyPi,
                    OpenCodeTool => NativeChoiceClient.OpenCode,
                    _ => null
                };
                if (client is null) return new(id, null, null);
            }
            return new(id, client, client is null ? null : ReadAnswer(result!), input);
        }
        return new(id, null, null);
    }

    private static NativeChoiceAnswer? ReadAnswer(JsonObject result)
    {
        if (result["is_error"] is { } error && (error is not JsonValue flag || !flag.TryGetValue<bool>(out var value) || value)) return null;
        var content = result["content"];
        if (content is JsonArray { Count: 1 } blocks && blocks[0] is JsonObject block && Text(block["type"]) == "text") content = block["text"];
        if (Text(content) is not { } payload || payload.Length > 25_000 || !payload.StartsWith(ResultPrefix, StringComparison.Ordinal)) return null;

        try
        {
            using var document = JsonDocument.Parse(payload[ResultPrefix.Length..]);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            using var properties = document.RootElement.EnumerateObject();
            if (!properties.MoveNext()) return null;
            var property = properties.Current;
            if (properties.MoveNext()) return null;
            if (property.NameEquals("option") && property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt32(out var option) && option is >= 1 and <= 5) return new(option, null);
            if (property.NameEquals("text") && property.Value.ValueKind == JsonValueKind.String
                && property.Value.GetString()?.Trim() is { Length: > 0 and <= 4096 } text) return new(null, text);
        }
        catch (JsonException) { }
        return null;
    }

    public static NativeToolUse Tool(NativeChoicePrompt prompt, string name)
    {
        var options = new JsonArray();
        foreach (var option in prompt.Options)
        {
            options.Add(new JsonObject
            {
                ["label"] = prompt.Client == NativeChoiceClient.OpenCode ? $"{options.Count + 1}. {option.Label}" : option.Label,
                ["description"] = option.Description ?? string.Empty
            });
        }
        var input = prompt.Client == NativeChoiceClient.OhMyPi
            ? new JsonObject { ["question"] = prompt.Question, ["language"] = prompt.Language, ["options"] = options }
            : new JsonObject
            {
                ["questions"] = new JsonArray(new JsonObject
                {
                    ["header"] = "AIT", ["question"] = prompt.Question, ["options"] = options, ["multiple"] = false
                })
            };
        if (prompt.IsApproval && prompt.Client == NativeChoiceClient.OhMyPi) input["approval"] = true;
        return new(prompt.ToolUseId, name, input);
    }

    private static string ToolName(NativeChoiceClient client) => client == NativeChoiceClient.OhMyPi ? OmpTool : OpenCodeTool;

    private static string? Header(HttpRequest request, string name) =>
        request.Headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0]?.Trim() : null;

    public static string? DecodePath(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '%') continue;
            if (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2])) return null;
            i += 2;
        }
        var decoded = Uri.UnescapeDataString(value);
        return decoded.Any(char.IsControl) ? null : decoded;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
