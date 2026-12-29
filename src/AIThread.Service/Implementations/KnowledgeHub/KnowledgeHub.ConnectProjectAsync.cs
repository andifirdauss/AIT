using AIThread.Common.DTOs;
using AIThread.Service.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task ConnectProjectAsync(Session session, Policy policy, CancellationToken ct)
    {
        var (project, state, _) = session;
        var options = policy.Enabled ? policy.Options : ClearKnowledge(policy.Options);
        if (state.Root.Length > 0 && !MatchesProject(state, project)) DisconnectProject(session);
        var root = project.RootPath;
        var bridge = options.Files ? await HubFiles.IgnoreBridgeAsync(root, ct) : HubFiles.Clean(root, state.Exports);
        var warnings = new List<string>();
        var cursor = await Choice("cursor", options.Cursor ? HubFiles.CursorFiles : [HubFiles.CursorFiles[0]]);
        var codex = await Choice("codex", [CodexMcpConfig.FileName]);
        var antigravity = await Choice("antigravity", [DesktopIntegration.AntigravityConfigFile]);
        var cli = new Dictionary<string, bool?>();
        foreach (var client in HubClients.All)
            if (DesktopIntegration.CliPart(client.Id) is not null)
                cli[client.Id] = await Choice(client.Id, [DesktopIntegration.CliConfigFile(client.Id)]);
        var linked = DesktopIntegration.Configure(project.Id, root, policy.Port, cursor, Enabled("claude"),
            options.Files, desktopPaths, codex, antigravity, cursorKnowledge: options.Cursor, cliChoices: cli);
        state.Enabled = true;
        state.PolicyRevision = policy.Revision;
        state.Options = options;
        _prepared.TryRemove(project.Id, out _);
        state.LastPreparedAt = null;
        state.Port = policy.Port;
        state.Root = root;
        state.Key = project.ProjectKey;
        state.CursorLinked = linked.Cursor;
        state.ClaudeLinked = linked.Claude;
        state.CodexLinked = linked.Codex;
        state.AntigravityLinked = linked.Antigravity;
        state.CliLinked = linked.Cli;
        state.Warnings = [.. linked.Warnings, .. warnings];
        state.BridgeWarning = bridge;
        Save(session);
        if (options.Files && bridge is null) await ExchangeAsync(session, ct);

        bool Enabled(string client) => HasKnowledge(options, client) || policy.DatabaseClients?.Contains(client) == true;

        async Task<bool?> Choice(string client, string[] paths)
        {
            if (!Enabled(client)) return false;
            var warning = await HubFiles.IgnoreAsync(root, paths, ct);
            if (warning is null) return true;
            warnings.Add($"{string.Join(", ", paths)}: {warning}");
            return null;
        }
    }
}
