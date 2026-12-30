using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    public async Task<ExecutorRoutingReportDto> GetAsync(Guid? projectId = null, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var projects = await db.Projects.AsNoTracking().OrderByDescending(p => p.LastSeenAt).ThenBy(p => p.Name)
            .Select(p => new ExecutorRoutingProjectDto(p.Id, p.Name)).ToListAsync(cancellationToken);
        if (projectId.HasValue && !projects.Any(p => p.Id == projectId))
            throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
        projectId ??= projects.FirstOrDefault()?.Id;
        var pool = await nodes.GetActiveAsync(NodeRole.Executor, cancellationToken);
        var runtime = await settings.GetRuntimeAsync(cancellationToken);
        var snapshot = await LoadAsync(db, projectId, pool, Scope(pool, runtime), true, false, cancellationToken);
        return new ExecutorRoutingReportDto(snapshot, projectId, projects, Days, HistoryLimit, MinimumSamples, AdvantagePoints);
    }
}
