using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/threads/{threadId:guid}/artifacts")]
[MyTasksLocal]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ThreadArtifactsController(IThreadArtifacts artifacts) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<ThreadArtifactIndexDto>> List(Guid threadId, CancellationToken cancellationToken) =>
        ApiResponse<ThreadArtifactIndexDto>.Ok(await artifacts.ListAsync(threadId, cancellationToken));

    [HttpGet("{versionId:guid}")]
    public async Task<IActionResult> Download(Guid threadId, Guid versionId, CancellationToken cancellationToken)
    {
        await using var download = await artifacts.OpenAsync(threadId, versionId, cancellationToken);
        if (download is null) return NotFound(ApiResponse<object>.Fail(Lang.T(
            "Cadangan tidak ditemukan atau tidak bisa dibaca. Periksa penyimpanan dan kunci proteksi AIT.",
            "Backup missing or unreadable. Check AIT storage and protection keys.")));

        var name = Path.GetFileName(download.Version.FilePath.Replace('\\', '/'));
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        Response.ContentLength = download.Version.Bytes;
        try
        {
            // The framework handles Content-Disposition, including non-ASCII file names. Never serve a project path.
            await Results.Stream(stream => download.CopyToAsync(stream, cancellationToken), "application/octet-stream", name)
                .ExecuteAsync(HttpContext);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Security.Cryptography.CryptographicException)
        {
            if (Response.HasStarted) HttpContext.Abort(); // A truncated response must never appear to be a complete download.
            else
            {
                Response.Clear();
                Response.Headers.CacheControl = "no-store";
                return UnprocessableEntity(ApiResponse<object>.Fail(Lang.T("Cadangan tidak bisa dibaca. Coba versi lain.",
                    "Backup unreadable. Try another version.")));
            }
        }
        return new EmptyResult();
    }
}
