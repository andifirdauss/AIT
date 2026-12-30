using System.Text.Json.Nodes;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptTrace
{
    public PromptTraceDto Get(Guid nodeId)
    {
        lock (_gate)
        {
            if (!_nodes.TryGetValue(nodeId, out var entry)) return new(false, []);
            if (!secrets.Enabled || entry.Until <= clock.GetUtcNow())
            {
                Clear(nodeId);
                return new(false, []);
            }
            return new(true, [.. entry.Calls]);
        }
    }

    public PromptTraceDto Set(Guid nodeId, bool enabled)
    {
        lock (_gate)
        {
            Clear(nodeId);
            if (!enabled || !secrets.Enabled) return new(false, []);
            var entry = new Entry(clock.GetUtcNow() + Window);
            _nodes.Add(nodeId, entry);
            entry.Expiry = clock.CreateTimer(_ =>
            {
                lock (_gate)
                    if (_nodes.GetValueOrDefault(nodeId) == entry) Clear(nodeId);
            }, null, Window, Timeout.InfiniteTimeSpan);
            return new(true, []);
        }
    }

    public void Clear(Guid nodeId)
    {
        lock (_gate)
            if (_nodes.Remove(nodeId, out var entry)) entry.Expiry?.Dispose();
    }

    public void Record(Guid nodeId, Guid threadId, string model, int attempt, JsonArray messages, JsonArray? tools)
    {
        lock (_gate)
        {
            if (!_nodes.TryGetValue(nodeId, out var entry)) return;
            if (!secrets.Enabled || entry.Until <= clock.GetUtcNow())
            {
                Clear(nodeId);
                return;
            }
            // Per message like the router does; a whole JSON string hides values behind quotes and escapes.
            var copy = (JsonArray)messages.DeepClone();
            secrets.RedactMessages(copy);
            foreach (var message in copy.OfType<JsonObject>())
                if (message["content"] is JsonArray parts)
                    foreach (var part in parts.OfType<JsonObject>())
                        if (part.ContainsKey("image_url")) part["image_url"] = Lang.T("[gambar tidak direkam]", "[image not captured]");
            var body = copy.ToJsonString();
            var schemas = (JsonArray?)tools?.DeepClone();
            secrets.RedactJson(schemas);
            if (!secrets.Enabled) return;
            var calls = schemas?.ToJsonString() ?? "[]";
            var truncated = body.Length > MaxMessageChars || calls.Length > MaxToolsChars;
            entry.Calls.Enqueue(new(threadId, clock.GetUtcNow(), model, attempt, truncated,
                Clip(body, MaxMessageChars), Clip(calls, MaxToolsChars)));
            while (entry.Calls.Count > MaxCallsPerNode) entry.Calls.Dequeue();
        }
    }

    private static string Clip(string value, int max) => value.Length <= max
        ? value
        : value[..max] + Lang.T("\n… dipotong", "\n… truncated");
}
