using AIThread.Common.DTOs;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService
{
    public async Task<BusinessRuleCatalogDto?> GetAsync(Guid projectId, string? search = null, bool uncovered = false,
        bool includeArchived = false, int skip = 0, CancellationToken cancellationToken = default)
    {
        if (await KeyAsync(projectId, cancellationToken) is not { Length: > 0 } key) return null;
        var query = search?.Trim();
        var results = new List<BusinessRuleDto>();
        var total = 0;
        await foreach (var rule in ReadRulesAsync(key, includeArchived, null, cancellationToken))
        {
            if (uncovered && rule.ActiveTests.Count > 0) continue;
            if (!string.IsNullOrEmpty(query) && !rule.RuleId.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !rule.Text.Contains(query, StringComparison.OrdinalIgnoreCase) && !rule.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !rule.Module.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (total++ >= skip && results.Count < PageSize) results.Add(rule);
        }
        return new BusinessRuleCatalogDto(total, results);
    }
}
