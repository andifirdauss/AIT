using AIThread.Common.DTOs;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed record TeamConflict(string File, string? Symbol, TeamActivityDto Other);

// One announcement per running thread, never a file lock. Dispose on completion, cancellation, failure or pause.
public sealed class TeamSession : IAsyncDisposable
{
    internal TeamSession(ProjectContext project, WorkspaceScope scope, ThreadRecorder recorder, string developer,
        ITeamActivityService team, Func<TeamSession, Task> release)
    {
        Project = project;
        Scope = scope;
        Recorder = recorder;
        Developer = developer;
        _release = release;
        _team = team;
    }

    private readonly Func<TeamSession, Task> _release;
    private readonly ITeamActivityService _team;
    internal async Task WarnAdditionalAsync(IReadOnlyList<PlanTask> tasks)
    {
        var overlaps = await _team.AnnounceAsync(this, tasks, CancellationToken.None);
        if (overlaps.Count == 0) return;
        var files = string.Join(", ", overlaps.Select(c => $"{c.File} ({c.Other.Developer})"));
        Recorder.Log(AIThread.Common.Enums.ActivityLevel.Warning, AIThread.Common.Localization.Lang.T(
            $"Tugas pemulihan atau perbaikan bersamaan dengan pekerjaan tim: {files}.",
            $"A restore or fix task overlaps active team work: {files}."));
    }
    internal ProjectContext Project { get; }
    internal WorkspaceScope Scope { get; }
    internal ThreadRecorder Recorder { get; }
    internal string Developer { get; }
    internal Guid Id => Recorder.Thread.Id;
    internal CancellationTokenSource Stop { get; } = new();
    internal Dictionary<string, TeamTarget> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Task? Pulse { get; set; }
    internal bool Warned { get; set; }
    internal bool Released { get; private set; }
    public async ValueTask DisposeAsync()
    {
        if (Released) return;
        Released = true;
        if (Pulse is not null)
        {
            await Stop.CancelAsync();
            await Pulse;
            await _release(this);
        }
        Stop.Dispose();
    }
}

public sealed partial class TeamActivityService(IDbContextFactory<AIThreadDbContext> factory, LongMemoryStore store,
    ISecretGuard secrets, TimeProvider time, ILogger<TeamActivityService> logger) : ITeamActivityService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
}
