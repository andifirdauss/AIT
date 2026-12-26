using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    public async Task<DeploymentReceiptDto?> ReportAsync(Guid projectId, ReportDeploymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var report = Validate(request);
        if (await ProjectAsync(projectId, cancellationToken) is not var (key, _)) return null;
        await using var db = await longStore.CreateGitAsync(cancellationToken);
        // Match names as the environment editor does, including on case-sensitive stores. Auto branches have no row.
        var registered = await db.ProjectEnvironments.AsNoTracking().Where(e => e.ProjectKey == key)
            .Select(e => new { e.Id, e.Name, e.Ref }).ToListAsync(cancellationToken);
        var environment = registered.FirstOrDefault(e => string.Equals(e.Name, request.Environment, StringComparison.OrdinalIgnoreCase));
        if (environment is null) return null;
        if (request.Ref is not null && request.Ref != environment.Ref)
            throw new DeploymentConflictException(Lang.T("Ref tidak sesuai dengan environment terdaftar.", "Ref does not match the registered environment."));

        report.ProjectKey = key;
        report.EnvironmentId = environment.Id;
        var matching = db.DeploymentEvents.AsNoTracking().Where(d => d.ProjectKey == key && d.EnvironmentId == environment.Id
            && d.EventKey == report.EventKey);
        if (await matching.FirstOrDefaultAsync(cancellationToken) is { } prior) return Duplicate(prior, report);
        db.DeploymentEvents.Add(report);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Concurrent deliveries can both miss the first read. Only acknowledge an actual matching row.
            if (await matching.FirstOrDefaultAsync(cancellationToken) is { } concurrent) return Duplicate(concurrent, report);
            if (!await db.ProjectEnvironments.AnyAsync(e => e.ProjectKey == key && e.Id == environment.Id, cancellationToken)) return null;
            throw;
        }
        return new DeploymentReceiptDto(false);
    }
}
