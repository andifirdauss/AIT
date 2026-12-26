using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private void RequireClient(Session session, string source)
    {
        var (project, state, _) = session;
        if (source == "cursor" && state.CursorLinked || source == "claude" && state.ClaudeLinked) return;
        if (source == "codex" && state.CodexLinked && DesktopIntegration.IsLinked(DesktopPart.CodexMcp,
            project.Id, project.RootPath, state.Port, desktopPaths ?? DesktopPaths.Detect())) return;
        throw new AppValidationException(Lang.T("Aplikasi ini belum dihubungkan ke proyek tersebut.", "This app is not connected to that project."));
    }
}
