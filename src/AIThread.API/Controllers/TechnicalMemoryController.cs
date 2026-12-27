using System.Net;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/projects/{id:guid}/technical-memory")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TechnicalMemoryController(IDbContextFactory<AIThreadDbContext> factory, ILearningPolicyStore learning) : ControllerBase
{
    public sealed record View(bool Enabled, IReadOnlyList<TechnicalFact> Facts);

    [HttpGet]
    public async Task<ActionResult<ApiResponse<View>>> Get(Guid id, CancellationToken ct)
    {
        var address = HttpContext.Connection.RemoteIpAddress;
        var origin = Request.Headers.Origin;
        if (address is null || !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            || !Uri.TryCreate($"{Request.Scheme}://{Request.Host}", UriKind.Absolute, out var uri) || !uri.IsLoopback
            || origin.Count != 0 && !string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, ApiResponse<View>.Fail(Lang.T("Hanya tersedia di komputer ini.", "Only available on this computer.")));

        await using var db = await factory.CreateDbContextAsync(ct);
        var project = await db.Projects.Where(p => p.Id == id).Select(p => new { p.RootPath, p.ProjectKey }).SingleOrDefaultAsync(ct);
        if (project == null) return NotFound(ApiResponse<View>.Fail(Lang.T("Proyek tidak ditemukan.", "Project not found.")));
        var facts = await TechnicalMemory.ReadAsync(id, project.ProjectKey, project.RootPath, learning, ct);
        var enabled = learning.Get(id).Mode is "balanced" or "automatic";
        return ApiResponse<View>.Ok(new View(enabled, enabled ? facts : []));
    }
}
