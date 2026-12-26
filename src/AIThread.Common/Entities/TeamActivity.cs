namespace AIThread.Common.Entities;

// Id is the thread id. No prompt, source text, full paths or session credentials are shared.
public class TeamActivity : BaseEntity
{
    public string ProjectKey { get; set; } = string.Empty;
    public string Developer { get; set; } = string.Empty;
    public string? Branch { get; set; }
    public string TargetsJson { get; set; } = "[]";
    public DateTime ExpiresAt { get; set; }
}
