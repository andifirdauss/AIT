using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private (bool Knowledge, bool Database) RequireClient(Session session, string source)
    {
        var (project, state, _) = session;
        var policy = GetPolicy();
        var knowledge = (policy.Revision == Guid.Empty || policy.Enabled) && HasKnowledge(state.Options, source);
        var database = policy.DatabaseClients?.Contains(source) == true;
        var part = source switch
        {
            "cursor" when state.CursorLinked => DesktopPart.CursorMcp,
            "claude" when state.ClaudeLinked => DesktopPart.ClaudeMcp,
            "codex" when state.CodexLinked => DesktopPart.CodexMcp,
            "antigravity" when state.AntigravityLinked => DesktopPart.AntigravityMcp,
            _ => state.CliLinked.Contains(source) ? DesktopIntegration.CliPart(source) : null
        };
        if (IsProvisioned(state, policy) && (knowledge || database) && part is { } client &&
            DesktopIntegration.IsLinked(client, project.Id, project.RootPath, state.Port, desktopPaths ?? DesktopPaths.Detect()))
        {
            CheckProject(session);
            return (knowledge, database);
        }
        throw new AppValidationException(Lang.T("Aplikasi ini belum dihubungkan ke proyek tersebut.", "This app is not connected to that project."));
    }
}
