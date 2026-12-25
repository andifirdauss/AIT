using System.Text;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<PlannerToolOutcome> ReadEnvironmentWikiAsync(Guid projectId, string? environment, IReadOnlyList<Guid> ids,
        HashSet<Guid> memoriesRead, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(environment) || ids.Count == 0)
            return new PlannerToolOutcome("Error: provide a nonempty environment and business wiki page ids.", null, true);

        try
        {
            var available = await environments.ListAsync(projectId, cancellationToken) ?? [];
            var production = environment.Equals("production", StringComparison.OrdinalIgnoreCase);
            var matches = available.Where(e => production ? e.IsProduction :
                e.Name.Equals(environment, StringComparison.OrdinalIgnoreCase) || e.Ref == environment).Take(2).ToList();
            if (matches.Count != 1)
                return new PlannerToolOutcome($"Unknown or ambiguous environment. Available: {string.Join(", ", available.Select(e => e.Name))}. No working wiki fallback.", null, true);
            var target = matches[0];
            if (!target.RefFound)
                return new PlannerToolOutcome($"Git ref {target.Ref} not found. Environment content and deployment unknown.", null, true);

            var requested = ids.Distinct().Take(50).ToList();
            var pages = await environmentWiki.GetForPlannerAsync(projectId, target.Name, requested, cancellationToken);
            var output = new StringBuilder($"Environment wiki: {target.Name} ({target.Ref}). Recorded Git presence for tracked sources only; manual and untracked sources may be included. Deployment unknown.\n");
            foreach (var page in pages)
                output.Append($"\n### {page.Module} — {page.Title} ({page.PageId}, v{page.Version})\n").Append(page.Content).Append('\n');
            foreach (var id in requested.Except(pages.Select(p => p.PageId)))
                output.Append($"\n{id}: no eligible wiki revision for this ref.\n");
            lock (memoriesRead) memoriesRead.UnionWith(pages.Select(p => p.PageId));
            return new PlannerToolOutcome(output.ToString(), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PlannerToolOutcome("Error: could not check the environment wiki. Ref contents and deployment unknown.", null, true);
        }
    }
}
