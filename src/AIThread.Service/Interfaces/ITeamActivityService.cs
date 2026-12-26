using AIThread.Common.DTOs;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;

namespace AIThread.Service.Interfaces;

public interface ITeamActivityService
{
    Task<TeamOverviewDto?> ListAsync(Guid projectId, CancellationToken cancellationToken);
    TeamSession Start(ProjectContext project, WorkspaceScope scope, ThreadRecorder recorder, string developer);
    Task<IReadOnlyList<TeamConflict>> AnnounceAsync(TeamSession session, IReadOnlyList<PlanTask> tasks, CancellationToken cancellationToken);
    Task<string?> BriefAsync(ProjectContext project, Guid threadId, CancellationToken cancellationToken);
}
