using AIThread.Common.Entities;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static bool MatchesProject(State state, Project project) => state.Key == project.ProjectKey &&
        string.Equals(state.Root, project.RootPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
