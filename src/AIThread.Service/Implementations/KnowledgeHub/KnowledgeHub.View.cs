using AIThread.Common.DTOs;
using AIThread.Service.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private HubProjectDto View(Session session, bool justConfigured = false)
    {
        var (p, s, _) = session;
        var options = s.Options;
        var check = s.Enabled && !justConfigured && (s.CursorLinked || s.ClaudeLinked || s.CodexLinked);
        var paths = check ? desktopPaths ?? DesktopPaths.Detect() : null;
        bool Linked(bool granted, DesktopPart part) => s.Enabled && granted &&
            (!check || DesktopIntegration.IsLinked(part, p.Id, p.RootPath, s.Port, paths));
        return new HubProjectDto(p.Id, p.Name, s.Enabled, options.Cursor, options.Claude, options.Files, options.Notifications,
            s.BridgeWarning is null ? s.Warnings : [.. s.Warnings, s.BridgeWarning],
            [.. s.Changes.Where(c => !s.Reports.Any(r => r.Status == "Pending" && r.ChangeId == c.Id)).Reverse()],
            [.. s.Reports.AsEnumerable().Reverse()], s.LastActivityAt, s.LastActivity, options.Codex,
            Linked(s.CursorLinked, DesktopPart.CursorMcp), Linked(s.ClaudeLinked, DesktopPart.ClaudeMcp), Linked(s.CodexLinked, DesktopPart.CodexMcp),
            s.Enabled && options.Files && s.BridgeWarning is null && (justConfigured || HubFiles.Ready(p.RootPath, s.Exports)),
            options.DesktopBudgetTokens, options.FileBudgetChars, options.AutoRefresh, s.LastPreparedAt);
    }
}
