namespace AIThread.Common.Entities;

// One publication, including an empty publication that retires a baseline. No workspace or policy data.
public sealed class SharedKnowledgeSnapshot : BaseEntity
{
    public string Scope { get; set; } = "";
    public string BranchKey { get; set; } = "";
    public string Branch { get; set; } = "";
    public string Commit { get; set; } = "";
    public string FindingsJson { get; set; } = "[]";
}
