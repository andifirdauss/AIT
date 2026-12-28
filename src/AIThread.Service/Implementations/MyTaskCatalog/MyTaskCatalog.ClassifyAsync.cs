using AIThread.Common.DTOs;
using AIThread.Common.Projects;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskCatalog
{
    public async Task<MyTaskClassification?> ClassifyAsync(string cwd, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(cwd) || cwd.Any(char.IsControl)) return null;
        var entries = await EntriesAsync(cancellationToken);
        var owners = ProjectFolders.Holding(entries, entry => entry.Project.Path, cwd).ToArray();
        if (owners.Length == 0)
        {
            var repository = ProjectFolders.Holding(entries, entry => entry.Root, cwd).FirstOrDefault();
            return repository is null ? null : new(repository.Key);
        }

        var first = owners[0];
        // A registered repo root is also an AIT execution scope, not proof that a note concerns an app inside it.
        if (first.Subpath.Length == 0 && entries.Any(entry => entry.Root.Equals(first.Root, StringComparison.OrdinalIgnoreCase) && entry.Subpath.Length != 0))
            return new(first.Key);
        if (owners.Skip(1).Any(entry => entry.Project.Path.Equals(first.Project.Path, StringComparison.OrdinalIgnoreCase)))
            return new(first.Key);
        return new(first.Key, first.Subpath.Length == 0 ? null : first.Subpath, first.Project.Id);
    }
}
