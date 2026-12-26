using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IBusinessRuleService
{
    Task<BusinessRuleCatalogDto?> GetAsync(Guid projectId, string? search = null, bool uncovered = false,
        bool includeArchived = false, int skip = 0, CancellationToken cancellationToken = default);

    Task<BusinessRuleDetailDto?> GetRuleAsync(Guid projectId, Guid pageId, string ruleId, CancellationToken cancellationToken = default);

    Task<string?> BriefAsync(Guid projectId, string prompt, CancellationToken cancellationToken);
}
