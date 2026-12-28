using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskCatalog
{
    private async Task<Entry[]> EntriesAsync(CancellationToken cancellationToken)
    {
        List<RegisteredProject> rows;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await using var db = await dbFactory.CreateDbContextAsync(timeout.Token);
            rows = await db.Projects.OrderBy(project => project.Id)
                .Select(project => new RegisteredProject(project.Id, project.Name, project.RootPath))
                .ToListAsync(timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is System.Data.Common.DbException or InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            logger.LogDebug("My Tasks project catalog unavailable ({ErrorType}).", ex.GetType().Name);
            return [];
        }

        return rows.Select(Describe).ToArray();
    }
}
