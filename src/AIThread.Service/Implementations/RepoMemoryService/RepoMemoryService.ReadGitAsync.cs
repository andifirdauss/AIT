using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static Task<GitResult> ReadGitAsync(string root, IReadOnlyList<string> args, CancellationToken cancellationToken, string? input = null) =>
        GitProcess.RunAsync(root, ["--no-replace-objects", .. args], cancellationToken, input, localOnly: true);
}
