using System.Data.Common;
using AIThread.Data.Memory;
using AIThread.Service.UnitTests;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    private async Task<TestImpact> ImpactAsync(UnitTestSession session, IReadOnlyCollection<string> files, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (session.Impact is { } previous && previous.Matches(files)) return previous;
        var impact = new TestImpact(files);
        if (session.Tests.Count > 0 && impact.NeedsGraph)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(limit.Token);
                await impact.TraceAsync(db, session.Project.ProjectId, limit.Token);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                (ex is DbException or OperationCanceledException || StoreErrors.IsUnreachable(ex)))
            {
                // Missing evidence can widen the selection, never exempt a required check.
                logger.LogWarning(ex, "Could not read verification call graph for project {ProjectId}.", session.Project.ProjectId);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return session.Impact = impact;
    }
}
