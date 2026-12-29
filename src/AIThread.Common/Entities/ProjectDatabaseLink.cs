namespace AIThread.Common.Entities;

public sealed class ProjectDatabaseLink
{
    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }
    public Guid DatabaseId { get; set; }
    public ProjectDatabase? Database { get; set; }
}
