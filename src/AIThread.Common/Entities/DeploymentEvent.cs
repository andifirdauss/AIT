namespace AIThread.Common.Entities;

// A receipt from CI/CD, not an inference from a Git branch. The environment id prevents name reuse.
public class DeploymentEvent : BaseEntity
{
    public Guid EnvironmentId { get; set; }
    public string ProjectKey { get; set; } = string.Empty;
    public string EventKey { get; set; } = string.Empty;
    public string Commit { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string? Note { get; set; }
    public DateTime OccurredAt { get; set; }
}
