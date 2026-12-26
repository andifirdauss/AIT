using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Data.Memory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    private async Task<IReadOnlyList<TeamActivityDto>> ReadAsync(IGitTrackingDb db, string key, Guid except, CancellationToken token)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var rows = await db.TeamActivities.AsNoTracking().Where(a => a.ProjectKey == key && a.Id != except && a.ExpiresAt > now)
            .OrderByDescending(a => a.ExpiresAt).ToListAsync(token);
        var items = new List<TeamActivityDto>(rows.Count);
        foreach (var row in rows)
        {
            if (!string.Equals(key, row.ProjectKey, StringComparison.Ordinal)) continue;
            try
            {
                var targets = JsonSerializer.Deserialize<List<TeamTarget>>(row.TargetsJson);
                if (targets is { Count: > 0 } && targets.All(t => !string.IsNullOrWhiteSpace(t?.Path)))
                    items.Add(new(row.Id, Safe(row.Developer, 200), row.Branch is null ? null : Safe(row.Branch, 250), row.ExpiresAt, targets));
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "Invalid team activity for thread {ThreadId}", row.Id);
            }
        }
        return items;
    }
}
