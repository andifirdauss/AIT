using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public sealed record MyTaskCatalogView(IReadOnlyList<MyTaskRepositoryOption> Repositories);
public sealed record MyTaskRepositoryOption(string Key, string Name, IReadOnlyList<MyTaskProjectOption> Projects);
public sealed record MyTaskProjectOption(Guid Id, string Name, string Subpath);

public interface IMyTaskCatalog
{
    Task<MyTaskCatalogView> ListAsync(CancellationToken cancellationToken);
    Task<MyTaskClassification?> ClassifyAsync(string cwd, CancellationToken cancellationToken);
}
