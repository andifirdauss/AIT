using AIThread.Common.DTOs;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    // Only validated, single-line metadata. Free text notes are never part of a model prompt.
    private static string Describe(DeploymentEventDto report) =>
        $"{report.Status} {report.Version} @ {report.Commit} ({report.OccurredAt:O}, source: {report.Source})";
}
