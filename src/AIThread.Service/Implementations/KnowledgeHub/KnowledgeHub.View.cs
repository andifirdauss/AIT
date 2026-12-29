using AIThread.Common.DTOs;
using AIThread.Service.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private HubProjectDto View(Session session)
    {
        var (p, s, _) = session;
        var options = s.Options;
        var active = IsActive(s);
        var paths = active ? desktopPaths ?? DesktopPaths.Detect() : null;
        bool Linked(bool granted, DesktopPart part) => active && granted && DesktopIntegration.IsLinked(part, p.Id, p.RootPath, s.Port, paths);
        var cursor = Linked(options.Cursor && s.CursorLinked, DesktopPart.CursorMcp);
        var claude = Linked(options.Claude && s.ClaudeLinked, DesktopPart.ClaudeMcp);
        var codex = Linked(options.Codex && s.CodexLinked, DesktopPart.CodexMcp);
        var antigravity = Linked(options.Antigravity && s.AntigravityLinked, DesktopPart.AntigravityMcp);
        var clients = HubClients.All.Where(client => client.Id switch
        {
            "cursor" => cursor,
            "claude" => claude,
            "codex" => codex,
            "antigravity" => antigravity,
            _ => HasKnowledge(options, client.Id) && s.CliLinked.Contains(client.Id) &&
                DesktopIntegration.CliPart(client.Id) is { } part && Linked(true, part)
        }).Select(client => client.Id).ToArray();
        return new HubProjectDto(p.Id, p.Name, active, options.Cursor, options.Claude, options.Files, options.Notifications,
            s.BridgeWarning is null ? s.Warnings : [.. s.Warnings, s.BridgeWarning],
            [.. s.Changes.Where(c => !s.Reports.Any(r => r.Status == "Pending" && r.ChangeId == c.Id)).Reverse()],
            [.. s.Reports.AsEnumerable().Reverse()], s.LastActivityAt, s.LastActivity, options.Codex,
            cursor, claude, codex,
            active && options.Files && s.BridgeWarning is null && HubFiles.Ready(p.RootPath, s.Exports),
            options.DesktopBudgetTokens, options.FileBudgetChars, options.AutoRefresh, s.LastPreparedAt, options.Antigravity,
            antigravity, clients);
    }
}
