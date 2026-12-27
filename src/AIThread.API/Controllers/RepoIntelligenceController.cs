using System.Net;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/projects/{id:guid}/repo-intelligence")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RepoIntelligenceController(IDbContextFactory<AIThreadDbContext> factory) : ControllerBase
{
    public sealed record Selection(Guid[]? ProjectIds);
    public sealed record Choice(Guid Id, string Name);

    private bool Local()
    {
        var address = HttpContext.Connection.RemoteIpAddress;
        var origin = Request.Headers.Origin;
        return address != null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            && Uri.TryCreate($"{Request.Scheme}://{Request.Host}", UriKind.Absolute, out var uri) && uri.IsLoopback
            && (origin.Count == 0 || string.Equals(origin, $"{Request.Scheme}://{Request.Host}", StringComparison.OrdinalIgnoreCase));
    }

    [HttpGet("projects")]
    public async Task<ActionResult<ApiResponse<List<Choice>>>> Projects(Guid id, CancellationToken ct)
    {
        if (!Local()) return StatusCode(403);
        await using var db = await factory.CreateDbContextAsync(ct);
        var choices = await db.Projects.AsNoTracking().OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new Choice(p.Id, p.Name)).ToListAsync(ct);
        return choices.Any(p => p.Id == id) ? ApiResponse<List<Choice>>.Ok(choices)
            : NotFound(ApiResponse<List<Choice>>.Fail(Lang.T("Project tidak ditemukan.", "Project not found.")));
    }

    [HttpPost, RequestSizeLimit(4096)]
    public async Task<ActionResult<ApiResponse<RepoGraph.Report>>> Analyze(Guid id, [FromBody] Selection request, CancellationToken ct)
    {
        if (!Local()) return StatusCode(403);
        var ids = request.ProjectIds;
        if (ids is not { Length: >= 1 and <= 5 } || !ids.Contains(id) || ids.Distinct().Count() != ids.Length)
            return BadRequest(ApiResponse<RepoGraph.Report>.Fail(Lang.T("Pilih project ini dan maksimal empat project lain.", "Select this project and up to four others.")));

        // GetContextAsync updates LastSeenAt. Project roots are server-only, including boundaries of nested registrations.
        await using var db = await factory.CreateDbContextAsync(ct);
        var registered = await db.Projects.AsNoTracking().Select(p => new { p.Id, p.RootPath }).ToDictionaryAsync(p => p.Id, p => p.RootPath, ct);
        if (ids.Any(key => !registered.ContainsKey(key)))
            return NotFound(ApiResponse<RepoGraph.Report>.Fail(Lang.T("Project tidak ditemukan.", "Project not found.")));
        return ApiResponse<RepoGraph.Report>.Ok(RepoGraph.Analyze(registered, ids, ct));
    }
}
