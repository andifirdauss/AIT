using System.Text.Json;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

internal static class CompositeReplies
{
    public static Dictionary<string, string>? Parse(ChatCompletionResult reply, string[] keys)
    {
        if (reply.FinishReason is not ("stop" or "end_turn") || reply.ToolCalls.Count > 0) return null;
        try
        {
            using var json = JsonDocument.Parse(reply.Content);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            var edits = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in json.RootElement.EnumerateObject())
            {
                if (!keys.Contains(item.Name) || item.Value.ValueKind != JsonValueKind.String || item.Value.GetString() is not { } text
                    || text.Contains("{{AIT_SECRET:", StringComparison.Ordinal) || !edits.TryAdd(item.Name, text)) return null;
            }
            return edits.Count == keys.Length ? edits : null;
        }
        catch (JsonException) { return null; }
    }
}
