namespace AIThread.Service.Interfaces;

public sealed record SharedFinding(string Module, string Text, string File, int Line, string Blob, string Branch, string Commit);

// The caller checks the current project's separate read/publish grants. A project key identifies a repo,
// not a user's consent. A cache hit is not a local verification: check each path, blob and line before reuse.
public interface ISharedKnowledge
{
    Task<IReadOnlyList<SharedFinding>> ReadAsync(string projectKey, string branch, string? commit, string policy,
        string analyzer, CancellationToken ct);

    // A complete approved publication; an explicitly empty snapshot retires the baseline.
    Task SaveAsync(string projectKey, string branch, string commit, string policy, string analyzer,
        IReadOnlyList<SharedFinding> findings, CancellationToken ct);
}
