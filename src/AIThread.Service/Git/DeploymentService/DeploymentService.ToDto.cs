using AIThread.Common.DTOs;
using AIThread.Common.Entities;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    private static DeploymentEventDto ToDto(DeploymentEvent row) =>
        new(row.EventKey, row.Commit, row.Version, row.Status, row.Source, row.OccurredAt, row.Note);
}
