using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskCatalog
{
    public async Task<MyTaskCatalogView> ListAsync(CancellationToken cancellationToken)
    {
        var entries = await EntriesAsync(cancellationToken);
        return new(entries.GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MyTaskRepositoryOption(group.Key, group.First().Repository,
                group.Select(entry => new MyTaskProjectOption(entry.Project.Id, entry.Project.Name, entry.Subpath))
                    .OrderBy(project => project.Name, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderBy(repository => repository.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
