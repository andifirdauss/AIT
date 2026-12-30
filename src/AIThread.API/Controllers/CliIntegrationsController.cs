using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

// The CLI menu: which coding CLIs can be pointed at this proxy, and the on/off toggle of each (globally or per project).
[ApiController]
[Route("api/cli")]
public class CliIntegrationsController(IEnumerable<ICliIntegration> integrations, IActivityLogService activityLog, ICliAdapterInstaller adapters) : ControllerBase
{
    [HttpGet]
    public ActionResult<ApiResponse<CliListDto>> List() =>
        ApiResponse<CliListDto>.Ok(new CliListDto(ProxyUrlResolver.Resolve(HttpContext), integrations.Select(i => i.Info).ToList()));

    [HttpGet("{id}/status")]
    public async Task<ActionResult<ApiResponse<CliStatusDto>>> Status(
        string id, [FromQuery] CliScope scope, [FromQuery] Guid? projectId, [FromQuery] string? proxyBaseUrl, CancellationToken cancellationToken)
    {
        if (Find(id) is not { } cli) return NotFound(ApiResponse<CliStatusDto>.Fail(Lang.T("CLI tidak dikenal.", "Unknown CLI.")));
        var status = await cli.GetStatusAsync(scope, projectId, ProxyUrl(proxyBaseUrl), cancellationToken);
        if (status.Enabled && scope == CliScope.Global && cli.Info.Adapter is { } adapter && LocalOnlyAttribute.Allowed(HttpContext))
            status = status with { Adapter = adapters.Inspect(adapter) };
        return ApiResponse<CliStatusDto>.Ok(status);
    }

    [HttpGet("{id}/projects")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ProjectCliStatusDto>>>> Projects(
        string id, [FromQuery] string? proxyBaseUrl, CancellationToken cancellationToken)
    {
        if (Find(id) is not { } cli) return NotFound(ApiResponse<IReadOnlyList<ProjectCliStatusDto>>.Fail(Lang.T("CLI tidak dikenal.", "Unknown CLI.")));
        return ApiResponse<IReadOnlyList<ProjectCliStatusDto>>.Ok(await cli.GetProjectStatusesAsync(ProxyUrl(proxyBaseUrl), cancellationToken));
    }

    [HttpPut("{id}/toggle")]
    public async Task<ActionResult<ApiResponse<CliStatusDto>>> Toggle(string id, CliToggleRequest request, CancellationToken cancellationToken)
    {
        if (Find(id) is not { } cli) return NotFound(ApiResponse<CliStatusDto>.Fail(Lang.T("CLI tidak dikenal.", "Unknown CLI.")));

        var proxyBaseUrl = ProxyUrl(request.ProxyBaseUrl);
        if (request.Enabled)
        {
            var info = cli.Info;
            if (info.Adapter is not null && !LocalOnlyAttribute.Allowed(HttpContext))
                return StatusCode(403, ApiResponse<CliStatusDto>.Fail(Lang.T("Aktifkan Full AIT dari komputer ini.", "Enable Full AIT on this computer.")));

            // The provider is useful even without an adapter. Report partial success and never force a repair.
            var applied = await cli.ApplyAsync(request.Scope, request.ProjectId, proxyBaseUrl, cancellationToken);
            if (applied.Enabled && request.Scope == CliScope.Global && info.Adapter is { } adapter)
                applied = applied with { Adapter = adapters.Activate(adapter) };
            var note = applied.Adapter?.Message ?? info.Note;
            var message = Lang.T($"{info.Name} diarahkan ke AIT. {note}", $"{info.Name} now points to AIT. {note}");
            if (applied.Adapter is { Ready: false }) activityLog.Warn("setting", message);
            else activityLog.Success("setting", message);
            return ApiResponse<CliStatusDto>.Ok(applied, message);
        }

        var reverted = await cli.RevertAsync(request.Scope, request.ProjectId, proxyBaseUrl, cancellationToken);
        activityLog.Info("setting", Lang.T($"Pengarahan {cli.Info.Name} ke AIT dihapus ({reverted.Path}).", $"{cli.Info.Name} no longer points to AIT ({reverted.Path})."));
        return ApiResponse<CliStatusDto>.Ok(reverted, Lang.T($"{cli.Info.Name} tidak lagi diarahkan ke AIT. Buka sesi baru agar berlaku.", $"{cli.Info.Name} no longer points to AIT. Open a new session for it to apply."));
    }

    private ICliIntegration? Find(string id) =>
        integrations.FirstOrDefault(i => string.Equals(i.Info.Id, id, StringComparison.OrdinalIgnoreCase));

    private string ProxyUrl(string? requested) =>
        string.IsNullOrWhiteSpace(requested) ? ProxyUrlResolver.Resolve(HttpContext) : requested.Trim();
}
