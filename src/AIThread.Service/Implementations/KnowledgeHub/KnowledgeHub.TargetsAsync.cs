using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public async Task<IReadOnlyList<HubWatchTarget>> TargetsAsync(CancellationToken ct)
    {
        var targets = new List<HubWatchTarget>();
        await EnabledProjectsAsync((project, state) => targets.Add(new HubWatchTarget(project.Id, project.RootPath, state.Options.Files)), ct);
        return targets;
    }
}
