using System.Text.Json;
using AIThread.Common.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    // Save before reading peers: simultaneous planners cannot both read an empty list then announce later.
    public async Task<IReadOnlyList<TeamConflict>> AnnounceAsync(TeamSession session, IReadOnlyList<PlanTask> tasks, CancellationToken cancellationToken)
    {
        var key = session.Project.Key;
        if (string.IsNullOrEmpty(key) || tasks.Count == 0) return [];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            var targets = await TargetsAsync(session, tasks, limit.Token);
            if (targets.Count == 0) return [];
            foreach (var target in targets) session.Targets[target.Path] = target;
            await using var db = await store.CreateGitAsync(limit.Token);
            var now = time.GetUtcNow().UtcDateTime;
            var row = await db.TeamActivities.SingleOrDefaultAsync(a => a.Id == session.Id, limit.Token);
            if (row is null)
            {
                await db.TeamActivities.Where(a => a.ProjectKey == key && a.ExpiresAt <= now).ExecuteDeleteAsync(limit.Token);
                row = new TeamActivity { Id = session.Id, ProjectKey = key, Developer = session.Developer };
                db.TeamActivities.Add(row);
            }
            row.Branch = session.Recorder.Thread.GitBranch is { } branch ? Safe(branch, 250) : null;
            row.ExpiresAt = now + Lifetime;
            row.TargetsJson = JsonSerializer.Serialize(session.Targets.Values);
            await db.SaveChangesAsync(limit.Token);
            session.Pulse ??= HeartbeatAsync(session);
            var peers = await ReadAsync(db, key, session.Id, limit.Token);
            var files = targets.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return peers.SelectMany(p => p.Targets.Where(t => files.Contains(t.Path))
                .Select(t => new TeamConflict(t.Path, t.Symbol, p))).ToList();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Warn(session, ex);
            return [];
        }
    }
}
