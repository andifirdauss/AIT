using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

// Target of the Claude Code plugin's hook (integrations/claude-plugin): may this folder's code changes go through AIT?
// Answers only on this machine, like the other hook targets.
[ApiController]
[Route("api/skill")]
[CliDelegationLocal]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class SkillGateController(ISkillGateService gate, ICliDelegationSettings delegation) : ControllerBase
{
    public sealed record DelegationSettings(bool? Enabled);

    [HttpGet("delegation")]
    public ApiResponse<DelegationSettings> GetDelegation() => ApiResponse<DelegationSettings>.Ok(new(delegation.IsEnabled()));

    [HttpPut("delegation")]
    public ActionResult<ApiResponse<DelegationSettings>> SetDelegation(DelegationSettings request)
    {
        if (request.Enabled is not { } enabled)
            throw new AppValidationException(Lang.T("Pilih apakah delegasi CLI diaktifkan.", "Specify whether CLI delegation is enabled."));

        try { delegation.SetEnabled(enabled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ApiResponse<DelegationSettings>.Fail(
                Lang.T("Pengaturan delegasi CLI tidak bisa disimpan.", "CLI delegation settings could not be saved.")));
        }
        return ApiResponse<DelegationSettings>.Ok(new(enabled));
    }

    [HttpGet("gate")]
    public async Task<ActionResult<ApiResponse<SkillGateDto>>> Gate([FromQuery] string? cwd, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cwd)) throw new AppValidationException(Lang.T("cwd wajib diisi.", "cwd is required."));

        // Legacy hooks already treat NotAProject as silent, for both prompts and edits.
        return ApiResponse<SkillGateDto>.Ok(delegation.IsEnabled()
            ? await gate.GetAsync(cwd, cancellationToken)
            : new(SkillGateState.NotAProject, null, null));
    }
}
