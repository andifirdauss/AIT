using System.Text.Json;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    // Called under the policy gate; project gates serialize changes with tool calls and report review.
    private async Task ApplyPolicyAsync(Policy policy, CancellationToken ct)
    {
        if (policy.Revision == Guid.Empty || !policy.HasAccess && _reconciledDisabled == policy.Revision) return;
        await using var db = await factory.CreateDbContextAsync(ct);
        var projects = await db.Projects.AsNoTracking().Select(p => new { p.Id, p.RootPath, p.ProjectKey }).ToListAsync(ct);
        var failed = false;
        foreach (var project in projects)
        {
            var stamp = (policy.Revision, project.RootPath, project.ProjectKey);
            if (_applied.TryGetValue(project.Id, out var applied) && applied == stamp) continue;
            if (!policy.HasAccess && !File.Exists(Path.Combine(_directory, $"{project.Id:N}.json"))) continue;
            try
            {
                var ready = await WithProjectAsync(project.Id, false, async session =>
                {
                    var (p, state, _) = session;
                    if (p.RootPath != project.RootPath || p.ProjectKey != project.ProjectKey) return false;
                    if (!policy.HasAccess)
                    {
                        DisconnectProject(session);
                        return true;
                    }
                    if (state.Enabled && state.PolicyRevision == policy.Revision && MatchesProject(state, p)) return true;
                    try { CheckProject(session); }
                    catch (AppValidationException ex)
                    {
                        if (state.PolicyRevision != policy.Revision)
                        {
                            state.Enabled = false;
                            state.PolicyRevision = policy.Revision;
                            state.Options = policy.Options;
                            state.Warnings = [ex.Message];
                            Save(session);
                        }
                        return false;
                    }
                    await ConnectProjectAsync(session, policy, ct);
                    return true;
                }, ct, skipMissing: true);
                if (ready) _applied[project.Id] = stamp;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                failed = true;
                logger.LogWarning(ex, "Could not apply the Knowledge Hub policy to project {ProjectId}", project.Id);
            }
        }
        if (!policy.HasAccess && !failed) _reconciledDisabled = policy.Revision;
    }
}
