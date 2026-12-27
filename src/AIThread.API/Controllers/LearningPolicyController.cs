using System.Net;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/settings/learning")]
[RequestSizeLimit(8192)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LearningPolicyController(ILearningPolicyStore store, IDbContextFactory<AIThreadDbContext> projects)
    : ControllerBase, IAsyncActionFilter
{
    public sealed record SaveRequest(LearningPolicy Policy, bool ConfirmPublishing = false);
    public sealed record OptInRequest(bool Background = false);
    public sealed record ProjectOption(Guid Id, string Name, string RootPath);

    async Task IAsyncActionFilter.OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        var origin = $"{Request.Scheme}://{Request.Host}";
        if (ip is null || !IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var local) || !local.IsLoopback
            || Request.Headers.Origin.Count != 0 && !string.Equals(Request.Headers.Origin, origin, StringComparison.OrdinalIgnoreCase))
        {
            context.Result = StatusCode(403, ApiResponse<object>.Fail(Lang.T(
                "Atur pembelajaran dari komputer ini.", "Manage learning on this computer.")));
            return;
        }
        if (context.ActionArguments.TryGetValue("projectId", out var value) && value is Guid id)
        {
            await using var db = await projects.CreateDbContextAsync(HttpContext.RequestAborted);
            if (!await db.Projects.AnyAsync(p => p.Id == id, HttpContext.RequestAborted))
            {
                context.Result = NotFound(ApiResponse<object>.Fail(Lang.T("Proyek tidak ditemukan.", "Project not found.")));
                return;
            }
        }
        await next();
    }

    [HttpGet("projects")]
    public async Task<ApiResponse<List<ProjectOption>>> Projects(CancellationToken ct)
    {
        await using var db = await projects.CreateDbContextAsync(ct);
        var options = await db.Projects.OrderBy(p => p.Name).ThenBy(p => p.RootPath)
            .Select(p => new ProjectOption(p.Id, p.Name, p.RootPath)).ToListAsync(ct);
        return ApiResponse<List<ProjectOption>>.Ok(options);
    }

    [HttpGet("global")]
    [HttpGet("{projectId:guid}")]
    public ApiResponse<LearningSettings> Get([FromRoute] Guid? projectId) =>
        ApiResponse<LearningSettings>.Ok(store.GetSettings(projectId));

    [HttpPut("global")]
    [HttpPut("{projectId:guid}")]
    public ApiResponse<LearningSettings> Save([FromRoute] Guid? projectId, SaveRequest request)
    {
        store.Save(projectId, request.Policy, request.ConfirmPublishing);
        return Get(projectId);
    }

    [HttpDelete("{projectId:guid}")]
    public ApiResponse<LearningSettings> Reset(Guid projectId)
    {
        store.Reset(projectId);
        return Get(projectId);
    }

    [HttpPost("{projectId:guid}/balanced")]
    public ActionResult<ApiResponse<LearningSettings>> EnableBalanced(Guid projectId, OptInRequest request) =>
        store.TryEnableBalanced(projectId, request.Background) ? Get(projectId)
            : Conflict(ApiResponse<LearningSettings>.Fail(Lang.T(
                "Pengaturan yang ada tidak diubah. Buka Pengaturan untuk meninjaunya.",
                "Existing settings were kept. Open Setting to review them.")));
}
