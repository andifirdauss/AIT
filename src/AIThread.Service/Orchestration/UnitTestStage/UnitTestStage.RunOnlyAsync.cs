using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.UnitTests;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    public async Task RunOnlyAsync(UnitTestSession session, PlanTests tests, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        session.Report.TestOnly = true;
        var selected = tests.Run.Contains(PlanTests.All, StringComparer.OrdinalIgnoreCase)
            ? session.Active.ToList()
            : tests.Run.Select(session.ByNumber).OfType<UnitTestCase>().Distinct().ToList();
        if (session.Absent.Count > 0) selected.RemoveAll(t => session.Absent.Contains(t.Id));
        recorder.Activity(Lang.T("Menjalankan unit test", "Running unit tests"));
        if (selected.Count == 0 || !session.CanRun)
        {
            await progress.NoticeAsync(session.CanRun ? Lang.T("Tidak ada test yang dijalankan.", "No test was run.") : Lang.T("Tidak ada runner test yang bisa dijalankan di mesin ini.", "No test runner can run on this machine."), cancellationToken);
            return;
        }

        var verdicts = new Dictionary<Guid, TestVerdict>();
        var toRun = new List<UnitTestCase>();
        foreach (var test in selected)
        {
            if (EnvironmentSkip(session, test) is { } skip) verdicts[test.Id] = skip;
            // Nothing changed since the planner's run_tests (or the baseline) ran it in this thread: that result is
            // this run's. It moves out of the baseline so the catalog records the run once, as manual.
            else if (!session.Cached.ContainsKey(test.Id) && session.Baseline.TryRemove(test.Id, out var earlier) && !earlier.Remembered)
            {
                verdicts[test.Id] = earlier;
            }
            else toRun.Add(test);
        }
        var round = new UnitTestRoundReport { Round = 1, Ran = toRun.Count };
        session.Report.Rounds.Add(round);
        if (toRun.Count > 0)
        {
            var execution = await executor.RunAsync(session.Project.RootPath, session.Suites, toRun, session.Timeout, retryFailures: true, cancellationToken);
            foreach (var (id, verdict) in execution.Verdicts) verdicts[id] = verdict;
            round.DurationMs = execution.DurationMs;
            round.Commands = execution.Suites.Select(s => s.Display).ToList();
        }

        foreach (var test in selected)
        {
            var verdict = verdicts[test.Id];
            session.After[test.Id] = verdict;
            var item = Item(session, test, isNew: false, decision: null);
            item.After = Lower(verdict.Result);
            item.Message = verdict.Message is null ? null : UnitTestText.Clip(verdict.Message, MaxMessageChars);
            item.SkipReason = verdict.SkipReason;
            item.DurationMs = verdict.DurationMs;
            item.Verdict = verdict.Result switch
            {
                UnitTestResult.Passed => verdict.Flaky ? UnitTestReportItem.Flaky : UnitTestReportItem.Ok,
                UnitTestResult.Failed or UnitTestResult.Error => UnitTestReportItem.Failing,
                UnitTestResult.NotFound => UnitTestReportItem.NotFound,
                _ => UnitTestReportItem.SkippedVerdict
            };
        }
        round.Passed = selected.Count(t => verdicts[t.Id].Result == UnitTestResult.Passed);
        round.Failed = selected.Count(t => verdicts[t.Id].IsFailure);
        round.Skipped = selected.Count - round.Passed - round.Failed;
        round.Regressions = selected.Where(t => verdicts[t.Id].IsFailure).Select(t => t.DisplayNumber).ToList();

        recorder.Log(round.Failed > 0 ? ActivityLevel.Warning : ActivityLevel.Success,
            Lang.T($"Unit test (tanpa perubahan kode): {selected.Count} test, {round.Passed} lolos, {round.Failed} gagal, {round.Skipped} dilewati.", $"Unit tests (no code change): {selected.Count} tests, {round.Passed} passed, {round.Failed} failed, {round.Skipped} skipped."));
    }
}
