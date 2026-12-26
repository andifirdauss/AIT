using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/business/projects/{projectId:guid}/rules")]
public class BusinessRulesController(IBusinessRuleService rules) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<BusinessRuleCatalogDto>>> Get(Guid projectId, CancellationToken cancellationToken,
        [FromQuery] string? search = null, [FromQuery] bool uncovered = false, [FromQuery] bool includeArchived = false, [FromQuery] int skip = 0) =>
        await rules.GetAsync(projectId, search, uncovered, includeArchived, skip, cancellationToken) is { } catalog
            ? ApiResponse<BusinessRuleCatalogDto>.Ok(catalog)
            : NotFound(ApiResponse<BusinessRuleCatalogDto>.Fail(Lang.T("Project tidak ditemukan.", "Project not found.")));

    [HttpGet("{pageId:guid}/{ruleId}")]
    public async Task<ActionResult<ApiResponse<BusinessRuleDetailDto>>> Detail(Guid projectId, Guid pageId, string ruleId, CancellationToken cancellationToken) =>
        await rules.GetRuleAsync(projectId, pageId, ruleId, cancellationToken) is { } rule
            ? ApiResponse<BusinessRuleDetailDto>.Ok(rule)
            : NotFound(ApiResponse<BusinessRuleDetailDto>.Fail(Lang.T("Aturan bisnis tidak ditemukan.", "Business rule not found.")));
}
