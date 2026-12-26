using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    private async Task ReleaseAsync(TeamSession session)
    {
        using var limit = new CancellationTokenSource(Timeout);
        try
        {
            await using var db = await store.CreateGitAsync(limit.Token);
            await db.TeamActivities.Where(a => a.Id == session.Id).ExecuteDeleteAsync(limit.Token);
        }
        catch (Exception ex) { Warn(session, ex); }
    }
}
