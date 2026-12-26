using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectMemoryKeys
{
    // Never attach a local deployment to another environment merely because the names are alike.
    private async Task RekeyEnvironmentsAsync(string oldKey, string newKey, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await longStore.CreateGitAsync(cancellationToken);
            var rows = await db.ProjectEnvironments.Where(e => e.ProjectKey == oldKey).ToListAsync(cancellationToken);
            if (rows.Count == 0) return;
            var names = (await db.ProjectEnvironments.Where(e => e.ProjectKey == newKey).Select(e => e.Name).ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (names.Contains(row.Name)) continue;
                row.ProjectKey = newKey;
                foreach (var receipt in await db.DeploymentEvents.Where(e => e.ProjectKey == oldKey && e.EnvironmentId == row.Id).ToListAsync(cancellationToken))
                    receipt.ProjectKey = newKey;
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not move registered environments from {OldKey} to {NewKey}.", oldKey, newKey);
        }
    }
}
