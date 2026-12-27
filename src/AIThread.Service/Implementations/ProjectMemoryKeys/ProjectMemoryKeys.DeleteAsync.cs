using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectMemoryKeys
{
    // Removes the memory of a project being deleted. Memory in a shared store belongs to every developer of the
    // project and is kept unless includeShared; a machine-only key is never shared, wherever it is stored.
    public async Task<int> DeleteAsync(Guid projectId, string projectKey, bool includeShared, CancellationToken cancellationToken)
    {
        var localKey = string.IsNullOrEmpty(projectKey) || ProjectKeyResolver.IsLocal(projectKey);
        var key = string.IsNullOrEmpty(projectKey) ? null : projectKey;
        var deleted = 0;

        if (!ShortStoreIsShared || includeShared || localKey)
            deleted += await DeleteShortAsync(r => (key is not null && r.ProjectKey == key) || (r.ProjectKey is null && r.ProjectId == projectId));

        if (!LongStoreIsShared || includeShared || localKey)
        {
            try
            {
                await using var db = await longStore.CreateAsync(cancellationToken);
                deleted += await db.LongMemories
                    .Where(m => (key != null && m.ProjectKey == key) || (m.ProjectKey == null && m.ProjectId == projectId))
                    .ExecuteDeleteAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not delete long memories of project {ProjectId}", projectId);
            }

            // The module list, code map and unit test catalog go with the memory they describe.
            if (key is not null)
            {
                try
                {
                    await using var catalog = await longStore.CreateCatalogAsync(cancellationToken);
                    await catalog.CodeMapEntries.Where(e => e.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    await catalog.ModuleMergeLogs.Where(l => l.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    await catalog.ProjectModules.Where(m => m.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    var prefix = SharedKnowledge.ProjectPrefix(key);
                    await catalog.SharedKnowledgeSnapshots.Where(s => s.Scope.StartsWith(prefix)).ExecuteDeleteAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not delete the module list and code map of project {ProjectId}", projectId);
                }

                try
                {
                    await using var git = await longStore.CreateGitAsync(cancellationToken);
                    await git.TeamActivities.Where(a => a.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    await git.DeploymentEvents.Where(e => e.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not remove active work and deployment receipts for {ProjectId}", projectId);
                }

                // The unit test catalog goes with them.
                try
                {
                    await using var unitTests = await longStore.CreateUnitTestsAsync(cancellationToken);
                    await unitTests.UnitTestRuns.Where(r => r.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    await unitTests.UnitTestCases.Where(t => t.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    await unitTests.UnitTestSettings.Where(s => s.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not delete the unit test catalog of project {ProjectId}", projectId);
                }

                // And the test accounts with the testing settings.
                try
                {
                    await using var testing = await longStore.CreateTestingAsync(cancellationToken);
                    await testing.TestAccounts.Where(a => a.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    await testing.TestingScenarios.Where(s => s.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                    await testing.TestingSettings.Where(s => s.ProjectKey == key).ExecuteDeleteAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not delete the test accounts of project {ProjectId}", projectId);
                }
            }
        }
        return deleted;
    }
}
