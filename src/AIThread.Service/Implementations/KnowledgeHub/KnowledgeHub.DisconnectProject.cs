using AIThread.Service.Desktop;
using AIThread.Service.Workspace.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private void DisconnectProject(Session session)
    {
        var (project, state, _) = session;
        _applied.TryRemove(project.Id, out _);
        if (!File.Exists(session.Path)) return;
        state.Enabled = false;
        state.CursorLinked = state.ClaudeLinked = state.CodexLinked = state.AntigravityLinked = false;
        state.CliLinked = [];
        state.LastPreparedAt = null;
        _prepared.TryRemove(project.Id, out _);
        Save(session);
        HubHeadCheckpoint.For(project.Id).Clear();
        var root = state.Root.Length == 0 ? project.RootPath : state.Root;
        var result = DesktopIntegration.Configure(project.Id, root, state.Port, false, false, false, desktopPaths);
        state.Warnings = result.Warnings;
        state.BridgeWarning = HubFiles.Clean(root, state.Exports);
        if (!MatchesProject(state, project)) state.Key = "";
        Save(session);
    }
}
