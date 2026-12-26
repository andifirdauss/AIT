using AIThread.Common.DTOs;
using AIThread.Service.Models;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService
{
    private async Task ResolveAsync(Guid projectId, List<BusinessRuleLinkDto> links, CancellationToken cancellationToken)
    {
        if (!links.Any(l => l.Kind is "file" or "function")) return;
        try
        {
            var snapshot = await structure.GetSnapshotAsync(projectId, cancellationToken);
            var files = links.Where(l => l.Kind == "file").Select(l => l.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < links.Count; i++) links[i] = BusinessRules.Resolve(links[i], snapshot, files);
        }
        catch (Exception ex) when (ex is AppValidationException or IOException or UnauthorizedAccessException)
        {
            // The wiki is shared; this machine need not have the source folder.
            logger.LogDebug(ex, "Could not resolve wiki references for project {ProjectId}", projectId);
        }
    }
}
