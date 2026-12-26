using System.Diagnostics;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Workspace;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // No Planner, restore, baseline, model-backed mapping, publishing or context packing for a standalone report.
    private async Task<ThreadResult> ImpactOnlyAsync(ThreadRequest request, ProjectContext project, RuntimeSettings settings,
        WorkspaceScope scope, ThreadRecorder recorder, ClientProgress progress, Stopwatch total, CancellationToken cancellationToken)
    {
        var title = Lang.T("Analisis dampak", "Impact analysis");
        await recorder.UpdateThreadAsync(t => { t.Status = ThreadStatus.Planning; t.PlanSummary = title; });
        var input = new PlannerInput(request, project, [], scope, settings);
        try
        {
            var files = await codeMapper.ResolveReferencesAsync(project, request.Prompt, cancellationToken);
            if (files.Count == 0 && Memory.CodeMapHeuristics.References(request.Prompt).Paths.Count == 0
                && await LastSessionThreadAsync(request.Session, recorder.Thread.Id, cancellationToken) is { } last)
                files = last.Files.Take(MaxSessionLabelFiles).ToList();
            input = input with { Files = files };
            var stored = await codeMapper.StoredAsync(project.Key, files, cancellationToken);
            input = input with { CodeMap = stored.Values.Select(e => new Memory.CodeMapHit(e.Path, e.Module, e.Layer, e.Area, e.Source)).ToList() };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Code map unavailable for local impact analysis of {ProjectId}.", project.ProjectId);
        }
        var answer = $"## {title}\n\n" + await ImpactReportAsync(input, cancellationToken);
        await progress.FinalAsync(answer, cancellationToken);
        await FinishAsync(recorder, ThreadStatus.Completed, answer, total, 0, null);
        recorder.Log(ActivityLevel.Info, Lang.T("Analisis dampak selesai tanpa menjalankan model atau mengubah file.",
            "Impact analysis completed without calling a model or editing files."));
        return new ThreadResult(recorder.Thread.Id, ThreadStatus.Completed, progress.Transcript, 0);
    }
}
