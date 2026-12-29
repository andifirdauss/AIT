using AIThread.Service.Workspace.Structure;

namespace AIThread.Service.Implementations;

public sealed partial class CodeStructureService
{
    public StructureSnapshot? CurrentSnapshot(Guid projectId) =>
        _projects.TryGetValue(projectId, out var entry) ? entry.Snapshot : null;
}
