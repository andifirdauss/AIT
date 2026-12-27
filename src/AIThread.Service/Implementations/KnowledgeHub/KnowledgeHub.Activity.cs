using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private void Activity(Session session, HubActivityKind kind, string source, string text)
    {
        var items = session.State.Activities;
        items.Add(new HubActivityDto(Guid.NewGuid(), session.Project.Id, kind, source, text, clock.GetUtcNow().UtcDateTime));
        if (items.Count > 500) items.RemoveAt(0);
    }
}
