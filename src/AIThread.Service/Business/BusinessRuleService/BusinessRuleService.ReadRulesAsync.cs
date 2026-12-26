using System.Runtime.CompilerServices;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService
{
    // Stream in display order. Reading old page bodies is opt-in: ordinary browsing and planning use only the working wiki.
    private async IAsyncEnumerable<BusinessRuleDto> ReadRulesAsync(string key, bool includeArchived, string[]? plannerIds,
        [EnumeratorCancellation] CancellationToken cancellationToken, HashSet<string>? names = null, string? filename = null)
    {
        await using var db = await store.CreateAsync(cancellationToken);
        var pages = db.BusinessPages.AsNoTracking().Where(p => p.ProjectKey == key);
        if (plannerIds is { Length: 1 })
        {
            var id = plannerIds[0];
            pages = pages.Where(p => p.Content.ToUpper().Contains(id));
        }
        else if (!includeArchived) pages = pages.Where(p => p.Content.ToUpper().Contains("BR-"));

        IQueryable<BusinessPage> query = pages.OrderBy(p => p.Module).ThenBy(p => p.Title).ThenBy(p => p.Id);
        if (plannerIds is not null)
        {
            // Never send a prompt to a shared database. Prefer matching modules from its own list, then recent pages.
            if (plannerIds.Length == 0 && filename is not null)
                query = pages.OrderByDescending(p => p.Content.ToUpper().Contains(filename)).ThenByDescending(p => p.UpdatedAt).ThenBy(p => p.Id);
            else if (plannerIds.Length == 0 && names is not null)
            {
                var modules = await pages.Select(p => p.Module).Distinct().Take(1_000).ToListAsync(cancellationToken);
                if (modules.Count == 0) yield break;
                var focus = modules.Where(names.Contains).ToList();
                query = pages.OrderByDescending(p => focus.Contains(p.Module)).ThenByDescending(p => p.UpdatedAt).ThenBy(p => p.Id);
            }
            query = query.Take(48);
        }
        HashSet<(Guid Page, string Rule)>? seen = includeArchived ? [] : null;
        HashSet<string>? active = null;
        var remaining = 600_000;
        var count = 0;
        await foreach (var page in query.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (plannerIds is not null && (remaining -= page.Content.Length) < 0) yield break;
            var rules = BusinessRules.Parse(page.Content);
            if (rules.Count == 0) continue;
            foreach (var rule in rules.Values)
            {
                if (plannerIds is { Length: > 0 } && !plannerIds.Contains(rule.Id)) continue;
                seen?.Add((page.Id, rule.Id));
                if (active is null && rule.Text.Contains("UT-", StringComparison.OrdinalIgnoreCase)) active = await ActiveNumbersAsync();
                yield return Summary(page, page.Version, rule, active);
                if (plannerIds is not null && ++count >= 600) yield break;
            }
        }
        if (seen is null) yield break;

        var revisions = from page in pages
                        join revision in db.BusinessPageRevisions.AsNoTracking() on page.Id equals revision.PageId
                        where revision.Version < page.Version && revision.Content.ToUpper().Contains("BR-")
                        orderby page.Module, page.Title, page.Id, revision.Version descending
                        select new { page.Id, page.Module, page.Title, Working = page.Version, revision.Version, revision.Content };
        await foreach (var revision in revisions.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            foreach (var rule in BusinessRules.Parse(revision.Content).Values)
            {
                if (!seen.Add((revision.Id, rule.Id))) continue;
                if (active is null && rule.Text.Contains("UT-", StringComparison.OrdinalIgnoreCase)) active = await ActiveNumbersAsync();
                var page = new BusinessPage { Id = revision.Id, Title = revision.Title, Module = revision.Module, Version = revision.Working };
                yield return Summary(page, revision.Version, rule, active);
            }
        }

        async Task<HashSet<string>> ActiveNumbersAsync()
        {
            await using var tests = await longStore.CreateUnitTestsAsync(cancellationToken);
            var numbers = tests.UnitTestCases.Where(t => t.ProjectKey == key && t.State == UnitTestState.Active).Select(t => t.Number);
            if (plannerIds is not null) numbers = numbers.Take(10_001);
            var activeNumbers = new HashSet<string>();
            await foreach (var number in numbers.AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Do not mistake a truncated catalog for evidence of an uncovered rule.
                if (plannerIds is not null && activeNumbers.Count == 10_000)
                    throw new InvalidOperationException("The test catalog exceeds the business-rule brief budget.");
                activeNumbers.Add(UnitTestCase.FormatNumber(number));
            }
            return activeNumbers;
        }
    }
}
