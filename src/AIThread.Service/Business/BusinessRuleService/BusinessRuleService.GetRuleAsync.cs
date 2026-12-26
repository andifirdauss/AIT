using AIThread.Common.DTOs;
using AIThread.Service.Git;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService
{
    public async Task<BusinessRuleDetailDto?> GetRuleAsync(Guid projectId, Guid pageId, string ruleId, CancellationToken cancellationToken = default)
    {
        if (await KeyAsync(projectId, cancellationToken) is not { Length: > 0 } key) return null;
        await using var db = await store.CreateAsync(cancellationToken);
        var page = await db.BusinessPages.AsNoTracking().SingleOrDefaultAsync(p => p.ProjectKey == key && p.Id == pageId, cancellationToken);
        if (page is null) return null;

        var history = new List<BusinessRuleRevisionDto>();
        BusinessRules.Rule? latest = null;
        var latestVersion = 0;
        var revisions = db.BusinessPageRevisions.AsNoTracking().Where(r => r.PageId == pageId && r.Version <= page.Version).OrderBy(r => r.Version);
        await foreach (var revision in revisions.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var content = revision.Version == page.Version ? page.Content : revision.Content;
            var rule = BusinessRules.Parse(content).GetValueOrDefault(ruleId);
            if (rule is not null) (latest, latestVersion) = (rule, revision.Version);
            var sources = (revision.SourceThreadIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct()
                .Select(id => new BusinessRuleSourceDto(id, false, null, [])).ToList();
            history.Add(new BusinessRuleRevisionDto(revision.Version, revision.Title, revision.CreatedAt, revision.EditKind,
                revision.Author, rule?.Text, rule?.Duplicate ?? false, sources));
        }
        // Imported pages may not have a corresponding revision. Show their working text but don't invent Git eligibility.
        var storedVersions = history.Count;
        if (history.LastOrDefault()?.Version != page.Version)
        {
            var current = BusinessRules.Parse(page.Content).GetValueOrDefault(ruleId);
            if (current is not null) (latest, latestVersion) = (current, page.Version);
            history.Add(new BusinessRuleRevisionDto(page.Version, page.Title, page.UpdatedAt ?? page.CreatedAt,
                page.LastEditKind, page.UpdatedBy, current?.Text, current?.Duplicate ?? false, []));
        }
        if (latest is null) return null;

        var ids = history.SelectMany(h => h.Sources).Select(s => s.ThreadId).Distinct().ToArray();
        await using var git = await longStore.CreateGitAsync(cancellationToken);
        var changes = await git.ThreadChanges.AsNoTracking().Where(c => c.ProjectKey == key && ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Ingested, c.State, c.Commits, c.GitBaseCommit }).ToDictionaryAsync(c => c.Id, cancellationToken);
        for (var i = 0; i < history.Count; i++)
        {
            var revision = history[i];
            if (revision.Sources.Count == 0) continue;
            history[i] = revision with { Sources = revision.Sources.Select(source =>
            {
                if (!changes.TryGetValue(source.ThreadId, out var change)) return source;
                var commits = ThreadChangeFiles.Commits(change.Commits);
                if (change.Ingested && change.GitBaseCommit is { Length: > 0 } original && !commits.Contains(original))
                    commits = [original, .. commits];
                return new BusinessRuleSourceDto(change.Id, change.Ingested, change.State, commits);
            }).ToList() };
        }

        var registered = await git.ProjectEnvironments.AsNoTracking().Where(e => e.ProjectKey == key)
            .OrderBy(e => e.Order).ThenBy(e => e.Name).Select(e => new { e.Name, e.Ref }).ToListAsync(cancellationToken);
        var environments = new List<BusinessRuleEnvironmentDto>();
        if (registered.Count > 0)
        {
            var seen = (await git.ChangePresences.Where(p => p.ProjectKey == key && ids.Contains(p.ThreadId))
                .Select(p => new { p.Environment, p.ThreadId }).ToListAsync(cancellationToken))
                .Select(p => (p.Environment.ToLowerInvariant(), p.ThreadId)).ToHashSet();
            foreach (var env in registered)
            {
                // Same cumulative condition as BusinessEnvService.BestRevision, including revisions *before* this rule.
                // A later manual edit cannot bypass an earlier unobserved tracked change.
                var name = env.Name.ToLowerInvariant();
                var best = history.Take(storedVersions).TakeWhile(r => r.Sources.All(s =>
                    !changes.ContainsKey(s.ThreadId) || seen.Contains((name, s.ThreadId)))).LastOrDefault();
                environments.Add(new BusinessRuleEnvironmentDto(env.Name, env.Ref, best?.Version, best?.Text, best?.Duplicate ?? false));
            }
        }

        var links = latest.Duplicate ? [] : BusinessRules.Links(latest.Text).Distinct().ToList();
        await ResolveAsync(projectId, links, cancellationToken);
        var (tests, candidates) = await TestsAsync(key, page.Module, latest, links, cancellationToken);
        var summary = Summary(page, latestVersion, latest, tests.Select(t => t.Number).ToHashSet());
        history.Reverse();
        return new BusinessRuleDetailDto(summary, history, environments, links, tests, candidates);
    }
}
