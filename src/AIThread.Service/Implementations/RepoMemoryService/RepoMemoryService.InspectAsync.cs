using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static async Task<Inspection> InspectAsync(RepoProject project, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(project.RootPath)) return new Inspection(null, LocalCheckoutRequired);

        var result = await ReadGitAsync(project.RootPath, ["rev-parse", "--verify", "HEAD^{commit}"], cancellationToken);
        var head = result.Output.Trim();
        if (!result.Ok || head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigit))
        {
            var marker = Path.Combine(project.RootPath, ".git");
            var hasGit = project.KeySource == ProjectKeySource.GitRemote || Directory.Exists(marker) || File.Exists(marker);
            if (!hasGit)
            {
                var inside = await ReadGitAsync(project.RootPath, ["rev-parse", "--is-inside-work-tree"], cancellationToken);
                if (!inside.Ok || inside.Output.Trim() != "true") return new Inspection(null, null);
            }
            return new Inspection(null, LocalCheckoutRequired);
        }

        var branch = await ReadGitAsync(project.RootPath, ["symbolic-ref", "--quiet", "HEAD"], cancellationToken);
        return new Inspection(new Snapshot(head, branch.Ok ? branch.Output.Trim() : "HEAD"), null);
    }
}
