using AIThread.Common.DTOs;
using AIThread.Common.Localization;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task RefreshAsync(Guid projectId, CancellationToken ct) =>
        WithProjectAsync(projectId, false, async session =>
        {
            var state = session.State;
            if (!IsActive(state)) return false;
            // Import first: a report left in the inbox while AIT was closed suppresses its reminder.
            if (state.Options.Files) await ExchangeAsync(session, ct, state.Options.AutoRefresh);
            var now = clock.GetUtcNow().UtcDateTime;
            var count = 0;
            for (var i = 0; i < state.Changes.Count; i++)
            {
                var change = state.Changes[i];
                if (change.Reminded || now - change.CreatedAt < Burst ||
                    state.Reports.Any(r => r.ChangeId == change.Id && r.Status == "Pending")) continue;
                state.Changes[i] = change with { Reminded = true };
                count++;
            }
            if (count == 0) return false;
            var text = Lang.T($"Ada {count} perubahan yang belum dilaporkan. Tambahkan laporan di Knowledge Hub.",
                $"Changes awaiting reports: {count}. Add a report in Knowledge Hub.");
            Activity(session, HubActivityKind.Reminder, "AIT", text);
            Notify(session, "reminder", text);
            return true;
        }, ct);
}
