namespace AIThread.Common.Entities;

// Team metadata only. Clone locations, machine IDs and permission to use context stay local.
public sealed class RepositoryIntegration : BaseEntity
{
    public string SourceKey { get; set; } = "";
    public string TargetKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Remote { get; set; }
    public string ContractsJson { get; set; } = "[]";
    public string ModulesJson { get; set; } = "[]";
    public string Verification { get; set; } = "";
}
