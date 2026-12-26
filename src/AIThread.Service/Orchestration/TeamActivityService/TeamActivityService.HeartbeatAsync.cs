using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    private async Task HeartbeatAsync(TeamSession session)
    {
        var token = session.Stop.Token;
        using var timer = new PeriodicTimer(Period, time);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                    limit.CancelAfter(Timeout);
                    await using var db = await store.CreateGitAsync(limit.Token);
                    var until = time.GetUtcNow().UtcDateTime + Lifetime;
                    var refreshed = await db.TeamActivities.Where(a => a.Id == session.Id && a.ProjectKey == session.Project.Key)
                        .ExecuteUpdateAsync(s => s.SetProperty(a => a.ExpiresAt, until), limit.Token);
                    if (refreshed == 0) Warn(session, new InvalidOperationException("Team activity lease expired or moved."));
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    Warn(session, ex);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
