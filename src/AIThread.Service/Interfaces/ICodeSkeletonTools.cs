using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Interfaces;

public interface ICodeSkeletonTools
{
    Task<string> OutlineAsync(ProjectContext project, WorkspaceScope scope, string? path, string? name, CancellationToken cancellationToken);

    Task<string> CallsAsync(ProjectContext project, WorkspaceScope scope, string? path, string? name, CancellationToken cancellationToken);

    Task<string?> BriefAsync(ProjectContext project, WorkspaceTools tools, IEnumerable<string> paths, string? member, int maxFiles, int maxChars, CancellationToken cancellationToken);
}
