using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.UnitTests;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    public async Task<IReadOnlyList<PlanTask>> RestoreAsync(UnitTestSession session, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        UnitTestRestoreResult result;
        try
        {
            result = await restorer.RestoreAsync(session.Project, session.Tests, session.Suites, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Missing unit tests of {Project} could not be restored.", session.Project.Name);
            recorder.Log(ActivityLevel.Warning, Lang.T($"Pemulihan unit test gagal: {ex.Message}", $"Unit test restore failed: {ex.Message}"));
            return [];
        }
        session.Absent.UnionWith(result.Absent);
        var report = session.Report;
        if (result.Warning is { } warning)
        {
            report.RestoreWarning = warning;
            // A planner can pause, fail or answer without verification. Save only the warning before the first pause.
            // FinishAsync replaces this checkpoint with the full report when there are other results.
            var checkpoint = new UnitTestReport { Outcome = UnitTestReport.RestoreOnly, RestoreWarning = warning };
            await recorder.UpdateThreadAsync(t => t.UnitTestJson = checkpoint.ToJson());
            var summary = warning.Summary();
            await progress.NoticeAsync($"{summary} · /progress", cancellationToken);
            recorder.Log(ActivityLevel.Warning, summary);
        }
        report.Restored.AddRange(result.Items);
        if (result.Tasks.Count > 0) recorder.Activity(Lang.T("Memulihkan unit test", "Restoring unit tests"));
        foreach (var note in result.Notes)
        {
            var safe = secrets.Redact(note);
            report.Notes.Add(safe);
            await progress.NoticeAsync(safe, cancellationToken);
        }
        report.AnnouncedNotes = result.Notes.Count;

        // A restore with notes only (nothing restored) logs the notes, not an empty list.
        if (result.Items.Count > 0)
            recorder.Log(ActivityLevel.Info, Lang.T("Unit test dipulihkan otomatis: ", "Unit tests restored automatically: ") + string.Join("; ", result.Items.Select(i => $"{i.Number} {RestoreLabel(i)}")));
        if (result.Notes.Count > 0)
            recorder.Log(ActivityLevel.Info, Lang.T("Catatan pemulihan unit test: ", "Unit test restore notes: ") + string.Join("; ", report.Notes));
        return result.Tasks;
    }
}
