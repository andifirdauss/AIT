using System.Text.Json;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/projects/{id:guid}/deployments")]
public sealed class DeploymentsController(IDeploymentService deployments, DeploymentWebhook webhook) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<ProjectDeploymentsDto>>> Get(Guid id, CancellationToken cancellationToken) =>
        await deployments.GetAsync(id, cancellationToken) is { } result
            ? ApiResponse<ProjectDeploymentsDto>.Ok(result)
            : NotFound(ApiResponse<ProjectDeploymentsDto>.Fail(Lang.T("Project tidak ditemukan atau belum punya key.", "Project not found or without a key.")));

    [HttpPost]
    [RequestSizeLimit(16 * 1024)]
    public async Task<ActionResult<ApiResponse<DeploymentReceiptDto>>> Report(Guid id, CancellationToken cancellationToken)
    {
        // Authenticate even loopback requests, before parsing the body or looking up projects.
        if (!webhook.Enabled)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<DeploymentReceiptDto>.Fail(
                Lang.T("Penerimaan laporan deployment belum diaktifkan.", "Deployment reporting is not enabled.")));
        if (!webhook.Authorized(Request.Headers))
            return Unauthorized(ApiResponse<DeploymentReceiptDto>.Fail(Lang.T("Token deployment tidak valid.", "Invalid deployment token.")));
        if (!Request.HasJsonContentType())
            return StatusCode(StatusCodes.Status415UnsupportedMediaType, ApiResponse<DeploymentReceiptDto>.Fail(
                Lang.T("Kirim laporan sebagai JSON.", "Send the report as JSON.")));

        ReportDeploymentRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<ReportDeploymentRequest>(Request.Body, JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            return BadRequest(ApiResponse<DeploymentReceiptDto>.Fail(Lang.T("JSON laporan tidak valid.", "Invalid report JSON.")));
        }
        if (request is null || DeploymentWebhook.ContainsCredential(Request.Headers, request))
            return BadRequest(ApiResponse<DeploymentReceiptDto>.Fail(Lang.T("Laporan tidak valid. Jangan sertakan token di isi laporan.",
                "Invalid report. Do not include the token in the body.")));
        try
        {
            return await deployments.ReportAsync(id, request, cancellationToken) is { } result
                ? ApiResponse<DeploymentReceiptDto>.Ok(result)
                : NotFound(ApiResponse<DeploymentReceiptDto>.Fail(Lang.T("Project atau environment terdaftar tidak ditemukan.",
                    "Project or registered environment not found.")));
        }
        catch (DeploymentConflictException ex)
        {
            return Conflict(ApiResponse<DeploymentReceiptDto>.Fail(ex.Message));
        }
    }
}
