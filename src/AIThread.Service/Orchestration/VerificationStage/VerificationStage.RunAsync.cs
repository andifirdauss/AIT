using System.Diagnostics;
using System.Text;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Verification;

namespace AIThread.Service.Orchestration;

public sealed partial class VerificationStage
{
    public async Task<VerificationResult> RunAsync(VerificationInput input, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        var report = new VerificationReport { Command = input.Build?.Display, ReviewerModel = input.Reviewer?.Model };
        var tasks = input.Plan.Tasks.ToList();
        var results = input.Execution.Results.ToList();
        var forModels = new StringBuilder();
        var order = input.NextTaskOrder;
        var buildCommand = input.Build;
        int executorTokens = 0, reviewerTokens = 0, testerTokens = 0, testFixRounds = 0;
        long fixWallMs = 0, fixSumMs = 0;

        for (var fixRound = 1; ; fixRound++)
        {
            var round = input.FirstRound + fixRound - 1;
            var current = new VerificationRound { Round = round };
            report.Rounds.Add(current);
            forModels.Append($"\n## Round {round}\n");

            // Review current files while the build runs; only a build that does not pass makes it read again.
            using var earlyReviewStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (buildCommand is not null)
                recorder.Activity(input.Reviewer is null ? Lang.T("Menjalankan build", "Running the build") : Lang.T("Menjalankan build dan review kode", "Building and reviewing code"));
            var earlyReview = buildCommand is not null && input.Reviewer is { } earlyReviewer
                ? ReviewAsync(earlyReviewer, input, tasks, results, null, recorder, progress, earlyReviewStop.Token)
                : null;

            BuildResult? build = null;
            if (buildCommand is not null)
            {
                build = await buildRunner.RunAsync(buildCommand, TimeSpan.FromSeconds(input.Settings.BuildTimeoutSeconds), cancellationToken);
                current.Build = ToReport(build, input.Scope);
                if (input.Journal is not null && build.StartError is null) ThreadBenchmark.Current?.Built();

                recorder.Log(build.Passed ? ActivityLevel.Success : ActivityLevel.Warning, Lang.T($"Verifikasi putaran {round}: {BuildReport.Headline(build)}.", $"Verification round {round}: {BuildReport.Headline(build)}."));
                forModels.Append(BuildReport.Format(build, input.Scope));
            }

            ReviewResult? review = null;
            if (input.Reviewer is { } reviewer)
            {
                recorder.Activity(Lang.T("Memeriksa kode", "Reviewing code"), build?.Succeeded == true ? Lang.T("Build berhasil", "Build passed") : null);
                // The early review overlaps the build. Measure only the time still spent waiting for it.
                var waiting = Stopwatch.GetTimestamp();
                review = await ReviewAfterBuildAsync(earlyReview, earlyReviewStop, reviewer, input, tasks, results, build, recorder, progress, cancellationToken);
                ThreadBenchmark.Current?.ReviewWait((long)Stopwatch.GetElapsedTime(waiting).TotalMilliseconds);
                reviewerTokens += review.Tokens;
                current.Review = new ReviewRoundReport { Approved = review.Approved, Summary = review.Summary, Issues = review.Issues.ToList(), Error = review.Error };
                ReportReview(review, round, recorder);
                forModels.Append(ReviewText(review));
            }

            var buildUsable = build is { TimedOut: false, StartError: null };
            var reviewUsable = review is { Error: null };

            // A move or an extract also changes its destination.
            var byId = tasks.GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            var changedFiles = results.Where(r => r.Status == ThreadTaskStatus.Succeeded)
                .SelectMany(r => byId.TryGetValue(r.TaskKey, out var t) && t.To is not null ? [r.File, t.To] : new[] { r.File })
                .ToList();

            // A locked build output can be stale; only a successful build (or no build command) permits tests.
            UnitTestCheck? unit = null;
            if (input.UnitTests is { } session && (build?.Succeeded == true || input.Build is null))
            {
                // Tests still failing after a fix round of their own: the tester's diagnosis did not hold, so the reviewer
                // node (usually the stronger model) triages them instead of the same cheap guess again.
                var triager = testFixRounds > 0 && input.Tester is not null && input.Reviewer is { } stronger ? stronger : input.Tester;
                recorder.Activity(fixRound == 1 ? Lang.T("Menjalankan unit test", "Running unit tests") : Lang.T("Menjalankan ulang unit test", "Rerunning unit tests"),
                    build?.Succeeded == true ? Lang.T("Build berhasil", "Build passed") : null);
                unit = await unitTestStage.CheckAsync(session,
                    new UnitTestCheckInput(input.Request, input.Plan, tasks, results, changedFiles, round, triager, recorder.Thread.Id, build is { Succeeded: true } ? buildCommand!.Projects : null),
                    recorder, progress, cancellationToken);
                current.UnitTests = unit.Round;
                testerTokens += unit.TesterTokens;
                forModels.Append(unit.ForModels);
            }
            else if (input.UnitTests is not null)
            {
                current.UnitTests = new UnitTestRoundReport
                {
                    Round = round,
                    NotRunReason = Lang.T("Unit test dilewati karena build belum berhasil.", "Unit tests skipped because the build did not succeed.")
                };
            }

            // A build that timed out or cannot start would do the same in the next round.
            if (build is not null && !buildUsable) buildCommand = null;
            var buildReviewProblems = (buildUsable && !build!.Passed) || (reviewUsable && review!.Issues.Count > 0);
            var testProblems = unit is { Issues.Count: > 0 };
            if (!buildReviewProblems && !testProblems)
            {
                current.Unfixable = unit?.Unfixable.ToList() ?? [];
                var incomplete = input.Build is not null && build?.Succeeded != true || review?.Error is not null;
                var hasPassingCheck = build?.Succeeded == true || review is { Error: null, Approved: true } || unit is { Round.Passed: > 0 };
                report.Outcome = unit is { Problems: > 0 } ? VerificationReport.Failed
                    : !incomplete && hasPassingCheck ? VerificationReport.Passed : VerificationReport.Unverified;
                if (report.Outcome == VerificationReport.Unverified)
                    report.Reason = incomplete
                        ? Lang.T("Build atau review tidak tuntas.", "The build or review did not complete successfully.")
                        : Lang.T("Tidak ada pemeriksaan yang lulus.", "No check passed.");
                if (current.Unfixable.Count > 0)
                    forModels.Append("Not fixable automatically:\n").Append(string.Concat(current.Unfixable.Select(u => $"- {u}\n")));
                break;
            }

            var canFixBuildReview = buildReviewProblems && fixRound <= input.Settings.MaxFixRounds;
            var canFixTests = testProblems && input.Settings.MaxFixRounds > 0 && testFixRounds < UnitTestStage.MaxFixRounds;
            var fix = FixTaskFactory.Create(round, canFixBuildReview && buildUsable ? build : null, canFixBuildReview && reviewUsable ? review : null, changedFiles, tasks,
                input.Scope, canFixTests ? unit!.Issues : null);
            current.Unfixable = fix.Unfixable.Concat(unit?.Unfixable ?? []).ToList();
            if (current.Unfixable.Count > 0)
                forModels.Append("Not fixable automatically:\n").Append(string.Concat(current.Unfixable.Select(u => $"- {u}\n")));

            report.Outcome = VerificationReport.Failed;
            if (!canFixBuildReview && !canFixTests)
            {
                var note = input.Settings.MaxFixRounds == 0
                    ? Lang.T("Perbaikan otomatis dimatikan (putaran perbaikan = 0); masalah dilaporkan apa adanya.", "Automatic fixes are off (fix rounds = 0); issues are reported as they are.")
                    : buildReviewProblems
                        ? Lang.T($"Masih ada masalah setelah {input.Settings.MaxFixRounds} putaran perbaikan.", $"Issues remain after {input.Settings.MaxFixRounds} fix round(s).")
                        : Lang.T($"Masih ada regresi unit test setelah {UnitTestStage.MaxFixRounds} putaran perbaikan.", $"Unit test regressions remain after {UnitTestStage.MaxFixRounds} fix round(s).");
                report.Reason = note;
                recorder.Log(ActivityLevel.Warning, Lang.T($"Verifikasi: {note}", $"Verification: {note}"));
                break;
            }
            if (fix.Tasks.Count == 0)
            {
                report.Reason = Lang.T("Masalah yang tersisa tidak bisa diperbaiki otomatis.", "The remaining issues cannot be fixed automatically.");
                recorder.Log(ActivityLevel.Warning, Lang.T($"Verifikasi: {current.Unfixable.Count} masalah tidak bisa diperbaiki otomatis.", $"Verification: {current.Unfixable.Count} issue(s) cannot be fixed automatically."));
                break;
            }
            if (canFixTests) testFixRounds++;

            var issues = (current.Build?.ErrorCount ?? 0) + (current.Review?.Issues.Count ?? 0) + (unit?.Issues.Count ?? 0);
            recorder.Activity(issues > 0 ? Lang.T($"Memperbaiki {issues} temuan", $"Fixing {issues} findings") : Lang.T("Memperbaiki kode", "Fixing code"),
                Lang.T($"Putaran {round} · {fix.Tasks.Count} tugas perbaikan", $"Round {round} · {fix.Tasks.Count} fix tasks"));
            recorder.Log(ActivityLevel.Info, Lang.T($"Verifikasi putaran {round}: {fix.Tasks.Count} tugas perbaikan.", $"Verification round {round}: {fix.Tasks.Count} fix task(s)."));

            var fixPlan = new ThreadPlan { Summary = input.Plan.Summary, Contract = input.Plan.Contract, Tasks = fix.Tasks.ToList() };
            var entities = await recorder.CreateTasksAsync(fixPlan, order);
            order += fix.Tasks.Count;

            // Automatic fixes are part of verification, not a second execution of the original plan.
            var execution = await executionEngine.RunAsync(new ExecutionRequest(fixPlan, entities, input.Executors, input.Scope, input.Settings, input.Journal, Nested: true), recorder, progress, cancellationToken);

            executorTokens += execution.Tokens;
            fixWallMs += execution.WallMs;
            ThreadBenchmark.Current?.FixTime(execution.WallMs);
            fixSumMs += execution.SumMs;
            tasks.AddRange(fix.Tasks);
            results.AddRange(execution.Results);
            current.FixTasks = fix.Tasks.Select(t => t.Id).ToList();
            forModels.Append($"Fix tasks: {string.Join(", ", execution.Results.Select(r => $"{r.TaskKey} {r.File} [{r.Status}]"))}\n");

            if (!execution.Results.Any(r => r.Status == ThreadTaskStatus.Succeeded))
            {
                report.Reason = Lang.T("Tidak ada tugas perbaikan yang berhasil; verifikasi dihentikan.", "No fix task succeeded; verification stopped.");
                break;
            }
        }

        forModels.Insert(0, $"Outcome: {report.Outcome}" +
                            (input.Build is null ? " (no build command)" : $" — build command `{input.Build.Display}`") +
                            (input.Reviewer is null ? ", no reviewer node" : string.Empty) +
                            (input.UnitTests is null ? string.Empty : ", with the project's unit tests") + "\n");

        var plan = new ThreadPlan { Summary = input.Plan.Summary, Answer = input.Plan.Answer, Contract = input.Plan.Contract, Tasks = tasks,
            Test = input.Plan.Test, Tests = input.Plan.Tests, Publish = input.Plan.Publish, OutsideFolders = input.Plan.OutsideFolders };
        var summary = new ExecutionSummary(results, input.Execution.WallMs + fixWallMs, input.Execution.SumMs + fixSumMs, input.Execution.Tokens + executorTokens);
        return new VerificationResult(report, plan, summary, executorTokens, reviewerTokens, forModels.ToString(), testerTokens);
    }
}
