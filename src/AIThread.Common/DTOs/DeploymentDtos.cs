namespace AIThread.Common.DTOs;

// OccurredAt is the provider's timestamp, not the receipt time. Require an explicit UTC suffix on the wire.
public record ReportDeploymentRequest(string Environment, string EventId, string Commit, string Version, string Status,
    string Source, string OccurredAt, string? Note = null, string? Ref = null);

public record DeploymentReceiptDto(bool Duplicate);

public record DeploymentEventDto(string EventId, string Commit, string Version, string Status, string Source,
    DateTime OccurredAt, string? Note);

// LastConfirmed can be older than the entire history window. RefCommit is only this clone's view of Git.
public record EnvironmentDeploymentsDto(string Environment, string Ref, string? RefCommit, bool IsProduction,
    DeploymentEventDto? LastConfirmed, IReadOnlyList<DeploymentEventDto> History);

public record ProjectDeploymentsDto(IReadOnlyList<EnvironmentDeploymentsDto> Environments);
