using AIThread.Common.Projects;
using AIThread.Service.Discovery;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskCatalog
{
    private static Entry Describe(RegisteredProject project)
    {
        var path = ProjectFolders.Normalize(project.Path);
        var root = GitRoot(path) ?? path;
        var remote = RepositoryRemote.Local(root);
        var key = remote is null ? "local:" + root.Replace('\\', '/') : remote.TrimEnd('/');
        if (key.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && remote is not null) key = key[..^4];
        var subpath = Path.GetRelativePath(root, path).Replace('\\', '/');
        return new(project with { Path = path }, root, key,
            remote is null ? Path.GetFileName(root) : key[(key.LastIndexOf('/') + 1)..], subpath == "." ? "" : subpath);
    }
}
