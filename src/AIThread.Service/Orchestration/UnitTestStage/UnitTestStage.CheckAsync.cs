using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.UnitTests;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    public async Task<UnitTestCheck> CheckAsync(UnitTestSession session, UnitTestCheckInput input, ThreadRecorder recorder, ClientProgress progress,
        CancellationToken cancellationToken)
    {
        var round = new UnitTestRoundReport { Round = input.Round };
        session.Report.Rounds.Add(round);
        var plan = input.Plan;

        RefreshSuites(session, plan);
        FindNewTests(session, plan, input.ThreadId);
        // A test left out at restore runs again once the change writes its file.
        session.Absent.RemoveWhere(id => session.Tests.FirstOrDefault(t => t.Id == id) is { } test
                                         && input.ChangedFiles.Any(f => string.Equals(f.Replace('\\', '/'), test.TestFile.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)));
        if (session.Suites.Count == 0)
        {
            round.NotRunReason = Lang.T("Tidak ada proyek test yang dikenali.", "No recognized test project.");
            return new UnitTestCheck(round, [], [], 0, 0, "Unit tests: not run — no recognized test project.\n");
        }
        if (!session.CanRun)
        {
            round.NotRunReason = Lang.T("Tidak ada runner test yang bisa dijalankan.", "No test runner could run.");
            return new UnitTestCheck(round, [], [], 0, 0,
                $"Unit tests: not run — no test runner can run on this machine: {string.Join("; ", session.Report.Problems)}\n");
        }
        // Include fix targets, even if they were not in the initial plan. A previous pass is not a pass on this revision.
        if (session.Report.Rounds.Count > 1) session.Impact = null;
        var impact = await ImpactAsync(session, input.ChangedFiles, cancellationToken);
        var selection = ThreadTestPolicy.IncludeRequested(session, plan, impact.Select(session, plan, [], input.Results));
        var tests = selection.Tests;
        if (tests.Count == 0)
        {
            round.NotRunReason = Lang.T("Tidak ada test yang terkait dengan file yang berubah.", "No tests match the changed files.");
            return new UnitTestCheck(round, [], [], 0, 0,
                $"Unit tests: AIT checked the project's catalog ({session.Active.Count()} active tests); none were related to the changed files.\n");
        }

        var verdicts = new Dictionary<Guid, TestVerdict>();
        var toRun = new List<UnitTestCase>();
        foreach (var test in tests)
        {
            if (EnvironmentSkip(session, test) is { } skip) verdicts[test.Id] = skip;
            else toRun.Add(test);
        }
        if (toRun.Count > 0)
        {
            recorder.Log(ActivityLevel.Info, selection.Describe(toRun));
            var execution = await executor.RunAsync(session.Project.RootPath, WithBuilt(session.Suites, input.BuiltProjects), toRun, session.Timeout,
                retryFailures: true, cancellationToken, selection.Priority, test =>
                {
                    var label = test.Number > 0 ? test.DisplayNumber : Lang.T("Test baru", "New test");
                    recorder.Log(ActivityLevel.Warning, Lang.T($"{label} gagal. Pemeriksaan lainnya tetap berjalan.", $"{label} failed. Remaining checks are still running."));
                });
            foreach (var (id, verdict) in execution.Verdicts) verdicts[id] = verdict;
            round.DurationMs = execution.DurationMs;
            round.Commands = execution.Suites.Select(s => s.Display).ToList();
        }
        round.Ran = toRun.Count;
        if (round.Ran == 0) round.NotRunReason = Lang.T("Semua test terkait dilewati karena lingkungan.", "All related tests were skipped because of the environment.");

        // A test written in this change is a dry-run test. One that fails on a missing database, network or config is not
        // isolated: it is a failure to fix, not a skip for "the environment" (the thread would pass with no test that ran).
        foreach (var test in session.NewTests)
        {
            if (verdicts.TryGetValue(test.Id, out var verdict) && verdict is { Result: UnitTestResult.Skipped, Requirement: not null })
                verdicts[test.Id] = new TestVerdict(UnitTestResult.Failed, verdict.DurationMs, verdict.Message ?? verdict.SkipReason, null);
        }

        var problems = new List<(UnitTestCase Test, UnitTestReportItem Item, string Label)>();
        var newIndex = 0;
        var changed = input.ChangedFiles.Select(RegressionLessons.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var test in tests)
        {
            var isNew = session.NewTests.Contains(test);
            if (isNew) newIndex++;
            var decision = isNew ? "new" : plan.Tests?.DecisionFor(test.DisplayNumber)?.Decision ?? PlanTests.Keep;
            var verdict = verdicts[test.Id];
            session.After[test.Id] = verdict;
            var baseline = session.Baseline.GetValueOrDefault(test.Id);

            var item = Item(session, test, isNew, decision);
            item.Baseline = baseline is null ? null : Lower(baseline.Result);
            item.BaselineCached = session.Cached.ContainsKey(test.Id);
            item.BaselineUnavailable = !isNew && session.BaselineClosed && baseline?.Result is not (UnitTestResult.Passed or UnitTestResult.Failed or UnitTestResult.Error);
            item.After = Lower(verdict.Result);
            item.Message = verdict.Message is null ? null : UnitTestText.Clip(verdict.Message, MaxMessageChars);
            item.SkipReason = verdict.SkipReason;
            item.DurationMs = verdict.DurationMs;
            item.Triage = null;
            item.TriageReason = null;
            item.Verdict = Classify(test, baseline, verdict, isNew, decision, item.BaselineUnavailable);
            if (!isNew)
            {
                // A later pass must not hide a skip, flaky retry, changed test or runner error.
                if (decision != PlanTests.Keep || verdict.Flaky || verdict.Remembered || verdict.SkipReason is not null
                    || verdict.Result is not (UnitTestResult.Passed or UnitTestResult.Failed)
                    || changed.Contains(RegressionLessons.Normalize(test.TestFile)))
                    session.Regressions[test.Id] = null;
                else if (verdict.Result == UnitTestResult.Passed && session.Regressions.GetValueOrDefault(test.Id) is { PassedRound: null } failure)
                    session.Regressions[test.Id] = failure with { PassedRound = input.Round };
            }
            if (item.IsProblem) problems.Add((test, item, isNew ? $"NEW-{newIndex}" : test.DisplayNumber));
        }

        round.Passed = tests.Count(t => verdicts[t.Id].Result == UnitTestResult.Passed);
        round.Failed = tests.Count(t => verdicts[t.Id].IsFailure);
        round.Skipped = tests.Count - round.Passed - round.Failed;
        round.Preexisting = tests.Where(t => session.Items[t.Id].Verdict == UnitTestReportItem.Preexisting).Select(t => session.Items[t.Id].Number).ToList();

        var issues = new List<ReviewIssue>();
        var unfixable = new List<string>();
        var testerTokens = 0;
        if (problems.Count > 0)
            testerTokens = await TriageAsync(session, input, problems, round, issues, unfixable, recorder, progress, cancellationToken);

        round.Regressions = tests.Select(t => session.Items[t.Id]).Where(i => i.IsProblem).Select(i => i.Number).ToList();
        round.FixTargets = issues.Select(i => i.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        ReportRound(session, tests, round, recorder);
        return new UnitTestCheck(round, issues, unfixable, round.Regressions.Count, testerTokens, ForModels(session, tests, round));
    }
}
