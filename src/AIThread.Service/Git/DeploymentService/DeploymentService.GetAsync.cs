using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    public Task<ProjectDeploymentsDto?> GetAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        GetAsync(projectId, Recent, cancellationToken);

    private async Task<ProjectDeploymentsDto?> GetAsync(Guid projectId, int historySize, CancellationToken cancellationToken)
    {
        if (await ProjectAsync(projectId, cancellationToken) is not var (key, root)) return null;
        await using var db = await longStore.CreateGitAsync(cancellationToken);
        // Select the most recent rows per binding in the store. A retried or late report never wins by receipt time.
        var events = db.DeploymentEvents.AsNoTracking().Where(d => d.ProjectKey == key);
        var bindings = await db.ProjectEnvironments.AsNoTracking().Where(e => e.ProjectKey == key)
            .OrderBy(e => e.Order).ThenBy(e => e.Name).Take(GitEnvironmentTracker.MaxEnvironments)
            .Select(e => new
            {
                e.Id, e.Name, e.Ref, e.IsProduction,
                History = events.Where(d => d.EnvironmentId == e.Id)
                    .OrderByDescending(d => d.OccurredAt).ThenByDescending(d => d.CreatedAt).ThenByDescending(d => d.EventKey)
                    .Take(historySize).ToList()
            }).ToListAsync(cancellationToken);
        var rows = new List<EnvironmentDeploymentsDto>(bindings.Count);
        foreach (var binding in bindings)
        {
            var history = binding.History.Select(ToDto).ToList();
            var confirmed = history.FirstOrDefault(d => d.Status is Deployed or RolledBack);
            if (confirmed is null && history.Count == historySize)
            {
                // A string of failures must not evict the last confirmation, even beyond the UI window.
                var older = await events.Where(d => d.EnvironmentId == binding.Id && (d.Status == Deployed || d.Status == RolledBack))
                    .OrderByDescending(d => d.OccurredAt).ThenByDescending(d => d.CreatedAt).ThenByDescending(d => d.EventKey)
                    .FirstOrDefaultAsync(cancellationToken);
                if (older is not null) confirmed = ToDto(older);
            }
            var head = await GitEnvironmentTracker.ResolveRefAsync(root, binding.Ref, cancellationToken);
            rows.Add(new EnvironmentDeploymentsDto(binding.Name, binding.Ref, head, binding.IsProduction, confirmed, history));
        }
        return new ProjectDeploymentsDto(rows);
    }
}
