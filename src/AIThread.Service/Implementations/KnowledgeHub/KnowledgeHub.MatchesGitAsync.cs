using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    // This verifies paths, never the meaning of a change or a model's claim about tests.
    private static async Task<bool> MatchesGitAsync(string root, string[] files, string? commit, CancellationToken ct)
    {
        Task<GitResult> Git(params string[] args) => GitProcess.RunAsync(root,
            ["--no-replace-objects", "--literal-pathspecs", "-c", "core.fsmonitor=false", .. args], ct,
            timeout: TimeSpan.FromSeconds(5), localOnly: true);
        if (commit is not null && !(await Git("merge-base", "--is-ancestor", commit, "HEAD")).Ok) return false;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in files.Chunk(15))
        {
            var result = commit is not null
                ? await Git(["diff-tree", "--root", "-m", "--no-commit-id", "--relative", "--no-renames", "--name-only", "-z", "-r", commit, "--", .. group])
                : await Git(["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--relative", "--name-only", "-z", "HEAD", "--", .. group]);
            if (result.Ok) found.UnionWith(GitProcess.Entries(result.Output));
            if (commit is null)
            {
                var added = await Git(["ls-files", "--others", "--exclude-standard", "-z", "--", .. group]);
                if (added.Ok) found.UnionWith(GitProcess.Entries(added.Output));
            }
        }
        return files.All(found.Contains);
    }
}
