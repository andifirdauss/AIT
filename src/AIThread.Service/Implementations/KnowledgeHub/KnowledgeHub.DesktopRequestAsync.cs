using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private Task<T> DesktopRequestAsync<T>(Guid projectId, string client, string operation,
        Func<Session, (bool Knowledge, bool Database), Task<T>> action, CancellationToken ct) =>
        WithProjectAsync(projectId, false, async session =>
        {
            var access = RequireClient(session, client);
            var start = clock.GetTimestamp();
            var response = await action(session, access);
            var elapsed = (long)clock.GetElapsedTime(start).TotalMilliseconds;
            var requests = session.State.Requests;
            requests.Add(new ObservedRequest(client, operation, clock.GetUtcNow().UtcDateTime, elapsed));
            if (requests.Count > 500) requests.RemoveAt(0);
            Activity(session, HubActivityKind.Request, client, operation);
            Save(session);
            return response;
        }, ct);
}
