using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController, ProgressLocal, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/progress/adapters")]
public sealed class AdapterEvidenceController(AdapterEvidence evidence, IThreadRegistry registry) : ControllerBase
{
    [HttpGet]
    public ApiResponse<IReadOnlyDictionary<string, AdapterRuntimeDto>> Get() =>
        ApiResponse<IReadOnlyDictionary<string, AdapterRuntimeDto>>.Ok(evidence.Snapshot());

    [HttpPost, RequestSizeLimit(512)]
    public ActionResult<ApiResponse<bool>> Report([FromBody] AdapterReport report)
    {
        // A delegated thread has no proxy request. A mapping may also expire before the first frame.
        if ((report.RequestId is Guid request && registry.ResolveRequest(request) is Guid mapped && mapped != report.ThreadId)
            || !evidence.Record(report))
            return BadRequest(ApiResponse<bool>.Fail(Lang.T("Bukti adapter tidak valid atau kedaluwarsa.",
                "Invalid or expired adapter evidence.")));
        return ApiResponse<bool>.Ok(true);
    }
}
