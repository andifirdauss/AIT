using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private void Notify(Session session, string kind, string text)
    {
        var (project, state, _) = session;
        var now = clock.GetUtcNow().UtcDateTime;
        state.LastActivity = text;
        state.LastActivityAt = now;
        // The Cursor hook, context retrieval and first save can belong to the same interaction.
        var send = state.Options.Notifications && (kind is "report" or "reminder" || state.LastNotice is null || now - state.LastNotice >= Burst
            || kind == "prompt" && state.LastKind != "prompt");
        if (send)
        {
            state.LastNotice = now;
            state.LastKind = kind;
        }
        Save(session);
        if (send) events.Publish(AppEvent.Create(AppEventTypes.HubNotice, new HubNoticeDto(project.Id, project.Name, kind, text)));
    }
}
