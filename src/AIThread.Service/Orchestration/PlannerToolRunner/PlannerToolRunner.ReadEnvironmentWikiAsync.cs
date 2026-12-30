using System.Text;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<PlannerToolOutcome> ReadEnvironmentWikiAsync(Guid projectId, string environment, IReadOnlyList<Guid> ids,
        HashSet<Guid> memoriesRead, InvestigationLog investigation, CancellationToken cancellationToken)
    {
        try
        {
            var available = await environments.ListAsync(projectId, cancellationToken) ?? [];
            var production = environment.Equals("production", StringComparison.OrdinalIgnoreCase);
            var matches = available.Where(e => production ? e.IsProduction :
                e.Name.Equals(environment, StringComparison.OrdinalIgnoreCase) || e.Ref == environment).Take(2).ToList();
            if (matches.Count != 1)
                return MemoryReadError(investigation, WikiReadFailure.UnknownEnvironment,
                    $"Unknown or ambiguous environment. Available: {string.Join(", ", available.Select(e => e.Name))}. No working wiki fallback.");
            var target = matches[0];
            if (!target.RefFound)
                return MemoryReadError(investigation, WikiReadFailure.MissingRef,
                    $"Git ref {target.Ref} not found. Environment content and deployment unknown.");

            var pages = await environmentWiki.GetForPlannerAsync(projectId, target.Name, ids, cancellationToken);
            var output = new StringBuilder($"Environment wiki: {target.Name} ({target.Ref}). Recorded Git presence for tracked sources only; manual and untracked sources may be included. Deployment unknown.\n");
            foreach (var page in pages)
            {
                var title = $"{page.Module} — {page.Title}";
                investigation.RecordWikiRead(new WikiRead(page.PageId, secrets.Redact(title), page.Version,
                    secrets.Redact(target.Name), secrets.Redact(target.Ref)));
                output.Append($"\n### {title} ({page.PageId}, v{page.Version})\n").Append(page.Content).Append('\n');
            }
            foreach (var id in ids.Except(pages.Select(p => p.PageId)))
            {
                investigation.RecordWikiFailure(WikiReadFailure.NoEligibleRevision);
                output.Append($"\n{id}: no eligible wiki revision for this ref.\n");
            }
            lock (memoriesRead) memoriesRead.UnionWith(pages.Select(p => p.PageId));
            return new PlannerToolOutcome(output.ToString(), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return MemoryReadError(investigation, WikiReadFailure.Unavailable,
                "Error: could not check the environment wiki. Ref contents and deployment unknown.");
        }
    }
}
