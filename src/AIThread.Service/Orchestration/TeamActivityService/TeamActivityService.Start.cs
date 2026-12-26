using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    public TeamSession Start(ProjectContext project, WorkspaceScope scope, ThreadRecorder recorder, string developer) =>
        new(project, scope, recorder, Safe(developer, 200), this, ReleaseAsync);
}
