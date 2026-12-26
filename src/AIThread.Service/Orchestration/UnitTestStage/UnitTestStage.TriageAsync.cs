using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.UnitTests;
using AIThread.Service.Verification;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    // The tester's verdict per failing test decides what gets fixed: the code for a regression, the test only when it
    // was written or updated in this change (or the planner kept a test the request deliberately changes). Without a
    // tester, or for a test it gave no usable verdict, the code under test is fixed. Returns the tester's tokens.
    private async Task<int> TriageAsync(UnitTestSession session, UnitTestCheckInput input, IReadOnlyList<(UnitTestCase Test, UnitTestReportItem Item, string Label)> problems,
        UnitTestRoundReport round, List<ReviewIssue> issues, List<string> unfixable, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        UnitTestTriageResult? triage = null;
        if (input.Tester is { } tester)
        {
            await progress.StepAsync(Lang.T($"🩺 Triase · {problems.Count} test gagal · {tester.Model}", $"🩺 Triage · {problems.Count} failing test(s) · {tester.Model}"), cancellationToken, hang: 3);
            var failures = problems.Select(p => new UnitTestFailure(p.Label, p.Test.Title, p.Test.Purpose ?? p.Test.Scenario, p.Item.Decision ?? PlanTests.Keep,
                p.Test.TestFile, Source(session, p.Test), p.Item.Message)).ToList();
            triage = await testerAgent.TriageAsync(new UnitTestTriageInput(tester, input.Request, input.Plan, input.Tasks, input.Results, failures),
                recorder, progress, cancellationToken);
            round.TesterModel = triage.Node?.Model ?? tester.Model;
            session.Report.TesterModel = round.TesterModel;
            if (triage.Error is not null)
            {
                await progress.DetailAsync(Lang.T($"🟡 Tester tidak memberi hasil: {triage.Error} — perbaikan diarahkan ke kode yang diuji.", $"🟡 The Tester gave no result: {triage.Error} — the fix goes to the code under test."), cancellationToken);
                recorder.Log(ActivityLevel.Warning, Lang.T($"Triase unit test gagal: {triage.Error}", $"Unit test triage failed: {triage.Error}"));
            }
            round.Triage = triage.Summary;
        }

        foreach (var (test, item, label) in problems)
        {
            var isNew = item.Decision == "new";
            var verdict = triage?.Verdicts.FirstOrDefault(v => string.Equals(v.Test, label, StringComparison.OrdinalIgnoreCase));
            // A test written in this change is a dry-run test: one that reaches a database, the network or a config file
            // while it runs is not isolated, so it is fixed, not skipped as "the environment" (that would let the thread
            // pass with no test that ran). A restore or build that cannot run here (a NuGet feed that needs credentials,
            // a missing SDK) is no fault of the test: that stays a skip.
            if (isNew && verdict?.Verdict == UnitTestTriageVerdict.Environment && !string.IsNullOrWhiteSpace(test.TestFile)
                && TestEnvironment.Classify(item.Message) is not null)
            {
                verdict = verdict with
                {
                    Verdict = UnitTestTriageVerdict.TestWrong,
                    File = test.TestFile,
                    Anchor = null,
                    Fix = $"The test is not isolated: it reaches {verdict.Reason ?? "a database, the network or a config file"}. " +
                          "Make it a dry-run test: fake or inject every database, network call, config and clock it touches (add the smallest refactor that lets the test pass a fake in), and keep the same scenario and assertions."
                };
            }
            item.Triage = verdict?.Verdict;
            item.TriageReason = verdict?.Reason;
            var firstIssue = issues.Count;
            switch (verdict?.Verdict)
            {
                case UnitTestTriageVerdict.Environment:
                    item.Verdict = UnitTestReportItem.SkippedVerdict;
                    item.SkipReason = Lang.T($"Lingkungan (menurut Tester): {verdict.Reason ?? "kebutuhan test tidak ada di mesin ini"}", $"Environment (according to the Tester): {verdict.Reason ?? "a requirement of the test is missing on this machine"}");
                    session.After[test.Id] = session.After[test.Id] with { Result = UnitTestResult.Skipped, SkipReason = item.SkipReason };
                    break;
                case UnitTestTriageVerdict.Flaky:
                    item.Verdict = UnitTestReportItem.Flaky;
                    session.Quarantine[test.Id] = verdict.Reason ?? Lang.T("Tester menilai test ini tidak stabil (gagal tanpa sebab di kode).", "The Tester judged this test flaky (fails without a cause in the code).");
                    break;
                case UnitTestTriageVerdict.TestWrong when isNew || item.Decision == PlanTests.Update:
                case UnitTestTriageVerdict.PlanWrong:
                    if (verdict.Verdict == UnitTestTriageVerdict.PlanWrong)
                    {
                        item.Decision = PlanTests.Update;
                        session.Report.Notes.Add(Lang.T($"{item.Number} diperbarui mengikuti perubahan perilaku yang diminta (menurut Tester): {verdict.Reason}", $"{item.Number} updated to follow the requested behaviour change (according to the Tester): {verdict.Reason}"));
                    }
                    issues.Add(new ReviewIssue(test.TestFile, verdict.Anchor, Problem(test, label, item, isNew),
                        verdict.Fix ?? $"Update the test to the behaviour the request asks for: {verdict.Reason}"));
                    break;
                case UnitTestTriageVerdict.Regression when verdict.File is { } file && (!IsTestFile(session, file) || isNew || item.Decision == PlanTests.Update):
                    issues.Add(new ReviewIssue(file, verdict.Anchor, Problem(test, label, item, isNew), verdict.Fix ?? CodeFix(test, isNew)));
                    break;
                default:
                    // No tester, no usable verdict, or a test of another developer the tester wanted changed.
                    if (verdict?.Verdict == UnitTestTriageVerdict.TestWrong)
                        session.Report.Notes.Add(Lang.T($"Tester menilai {item.Number} salah, tetapi test lama hanya boleh diubah lewat keputusan update; yang diperbaiki kodenya.", $"The Tester judged {item.Number} wrong, but an existing test may only change through an update decision; the code was fixed instead."));
                    MechanicalIssues(session, input, test, label, item, isNew, issues, unfixable);
                    break;
            }
            if (isNew || session.Regressions.TryGetValue(test.Id, out var previous) && previous is null) continue;
            // Multiple candidates cannot tell us which edit repaired this test. A later regression replaces
            // an earlier diagnosis, but a disputed or unstable test stays excluded even if it passes later.
            session.Regressions[test.Id] = item.Verdict == UnitTestReportItem.Regression
                && verdict?.Verdict is null or UnitTestTriageVerdict.Regression
                && issues.Count == firstIssue + 1 && !IsTestFile(session, issues[firstIssue].File)
                && session.Baseline.GetValueOrDefault(test.Id) is { Result: UnitTestResult.Passed, Flaky: false }
                ? new RegressionEvidence(input.Round, issues[firstIssue].File, verdict?.Reason)
                : null;
        }
        return triage?.Tokens ?? 0;
    }
}
