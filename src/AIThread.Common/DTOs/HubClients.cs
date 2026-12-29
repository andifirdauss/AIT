namespace AIThread.Common.DTOs;

public sealed record HubClient(string Id, string Name, string? FullCliId = null);
public sealed record HubClientStatusDto(string Id, string Name, string? FullCliId, bool Knowledge, bool Database);
public sealed record HubClientToggleRequest(string Mode, bool Enabled);
public sealed record HubIdentityDto(string ProjectName, bool Knowledge, bool Database);

public static class HubClients
{
    public static IReadOnlyList<HubClient> All { get; } = Array.AsReadOnly<HubClient>([
        new("claude-code", "Claude Code", "claude-code"),
        new("codex", "Codex CLI / Desktop", "codex"),
        new("gemini-cli", "Gemini CLI", "gemini-cli"),
        new("opencode", "OpenCode CLI / Desktop", "opencode"),
        new("qwen-code", "Qwen Code", "qwen-code"),
        new("oh-my-pi-provider", "oh-my-pi", "oh-my-pi-provider"),
        new("cursor", "Cursor"),
        new("claude", "Claude Desktop"),
        new("antigravity", "Antigravity Desktop / CLI")
    ]);

    public static bool IsKnown(string id) => All.Any(client => client.Id == id);
}
