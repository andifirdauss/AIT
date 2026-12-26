using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static HubProjectDto View(Session session)
    {
        var (p, s, _) = session;
        var options = s.Options;
        return new HubProjectDto(p.Id, p.Name, s.Enabled, options.Cursor, options.Claude, options.Files, options.Notifications,
            s.BridgeWarning is null ? s.Warnings : [.. s.Warnings, s.BridgeWarning],
            [.. s.Changes.Where(c => !s.Reports.Any(r => r.Status == "Pending" && r.ChangeId == c.Id)).Reverse()],
            [.. s.Reports.AsEnumerable().Reverse()], s.LastActivityAt, s.LastActivity);
    }
}
