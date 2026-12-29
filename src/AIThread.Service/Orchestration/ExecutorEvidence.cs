using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Memory;
using AIThread.Service.UnitTests;
using AIThread.Service.Verification;

namespace AIThread.Service.Orchestration;

internal static class ExecutorEvidence
{
    public static readonly string[] Kinds = ["frontend", "backend", "sql", "tests", "other"];

    public static string Kind(string file)
    {
        var layer = CodeMapHeuristics.Layer(file);
        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (layer == MemoryLayer.Test || file.EndsWith("_test.go", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(file).StartsWith("test_", StringComparison.OrdinalIgnoreCase)) return "tests";
        if (extension == ".sql") return "sql";
        if (layer == MemoryLayer.UI) return "frontend";
        if (layer == MemoryLayer.Infra) return "other";
        if (layer is MemoryLayer.Entry or MemoryLayer.Logic or MemoryLayer.Data) return "backend";
        return extension switch
        {
            ".js" or ".ts" or ".mjs" or ".cjs" or ".mts" or ".cts" => "frontend",
            ".cs" or ".vb" or ".fs" or ".py" or ".java" or ".kt" or ".go" or ".rb" or ".php" or ".rs"
                or ".swift" or ".dart" or ".scala" or ".ex" or ".exs" or ".c" or ".cpp" or ".cc" => "backend",
            _ => "other"
        };
    }

    public static ExecutorKindDto? ForTask(ExecutorRoutingSnapshot? snapshot, PlanTask task, string? kind = null)
    {
        if (snapshot is null || snapshot.Kinds.Count == 0) return null;
        kind ??= Kind(task.File);
        var group = snapshot.Kinds.FirstOrDefault(k => k.Kind == kind);
        if (group?.Profiles is not { Count: > 0 } profiles) return group;
        var profile = Profile(task.File, task.IsCreate ? PlanTask.Create : PlanTask.Edit,
            task.Instruction.Length, task.DependsOn is { Count: > 0 });
        // Never turn an unrelated specialist (or the aggregate across conflicting specialists) into a preference.
        return profiles.FirstOrDefault(p => p.Profile == profile)
            ?? new ExecutorKindDto(kind, null, [], null, "profile") { Profile = profile };
    }

    // Use only features known before dispatch and retained on ThreadTask. Stack is a file-format hint,
    // not a claim that a specific package was installed. No source reads, model calls or prompt retention.
    public static ExecutorProfileDto Profile(string file, string action, int instructionLength, bool dependent)
    {
        var (language, stack) = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".cs" => ("C#", ".NET"), ".fs" => ("F#", ".NET"), ".vb" => ("VB", ".NET"),
            ".cshtml" => ("C#", "Razor"), ".razor" => ("C#", "Blazor"),
            ".aspx" or ".ascx" or ".master" => ("ASP.NET", "Web Forms"), ".xaml" => ("XAML", ".NET"),
            ".jsx" => ("JavaScript", "JSX"), ".tsx" => ("TypeScript", "JSX"),
            ".js" or ".cjs" or ".mjs" => ("JavaScript", "JS"), ".ts" or ".cts" or ".mts" => ("TypeScript", "JS"),
            ".vue" => ("Vue", "Vue"), ".svelte" => ("Svelte", "Svelte"),
            ".htm" or ".html" => ("HTML", "Web"), ".css" => ("CSS", "Web"),
            ".scss" or ".sass" => ("Sass", "Web"), ".less" => ("Less", "Web"),
            ".sql" => ("SQL", "SQL"), ".py" => ("Python", "Python"), ".go" => ("Go", "Go"),
            ".java" => ("Java", "JVM"), ".kt" => ("Kotlin", "JVM"), ".scala" => ("Scala", "JVM"),
            ".php" when file.EndsWith(".blade.php", StringComparison.OrdinalIgnoreCase) => ("PHP", "Blade"),
            ".php" => ("PHP", "PHP"), ".rb" => ("Ruby", "Ruby"), ".rs" => ("Rust", "Rust"),
            ".swift" => ("Swift", "Swift"), ".dart" => ("Dart", "Dart"), ".ex" or ".exs" => ("Elixir", "BEAM"),
            ".c" => ("C", "C"), ".cc" or ".cpp" => ("C++", "C++"),
            _ => ("unknown", "unknown")
        };
        var complexity = instructionLength >= 1000 || dependent && instructionLength >= 300 ? "complex"
            : dependent || instructionLength >= 300 ? "standard" : "simple";
        return new(language, stack, action, complexity);
    }

    public static void Qualify(Dictionary<string, ExecutorTaskSampleDto> answers, IReadOnlyList<TaskResult> tasks,
        VerificationReport? report, UnitTestReport? unit, TestingReport? testing, UnitTestSession? session, string? reviewer)
    {
        var first = report?.Rounds.FirstOrDefault();
        if (first is { Round: not 1 } || report is not null && first is null) return;
        var single = tasks.Count == 1;
        var noFix = report?.Rounds.Count is not > 1 && first?.FixTasks.Count is not > 0;
        var clean = noFix && tasks.All(t => t.Status == ThreadTaskStatus.Succeeded)
            && (report is null || ChangeEvidence.HasPassingCheck(report))
            && unit?.Outcome is not UnitTestReport.Failed && first?.UnitTests?.Regressions.Count is not > 0
            && testing is null or { Outcome: TestingReport.Passed } or { Outcome: TestingReport.Skipped, Level: TestPlan.None };
        var review = first?.Review is { Error: null } && reviewer is not null && reviewer == report?.ReviewerModel ? first.Review : null;
        var targets = TargetChecks(tasks, first?.UnitTests, session, clean);
        if (review is null && first?.Build is null && targets.Count == 0 && testing is null) return;
        var regime = ThreadBenchmark.Fingerprint(new
        {
            single, command = report?.Command, reviewer = report?.ReviewerModel, mode = unit?.Mode,
            suites = unit?.Suites, level = testing?.Level, tester = testing?.TesterModel
        });
        foreach (var task in tasks)
        {
            if (!answers.TryGetValue(task.TaskKey, out var sample) || sample.Corrected || FinalReport.IsFixTask(task.TaskKey)
                || task.Status != ThreadTaskStatus.Succeeded || !Edited(task.Diff)
                || !single && tasks.Count(t => RegressionLessons.SameFile(task.File, t.File)) != 1) continue;

            var file = RegressionLessons.Normalize(task.File);
            var issue = review?.Issues.Any(i => !i.Create && RegressionLessons.SameFile(i.File, file)) == true;
            bool? passed = null;
            string? check = null;
            if (single)
            {
                // Only change in the thread. Keep the inspection regime separate, even within one project.
                var build = first?.Build?.Status;
                if (first?.Review is not null && review is null || build is not (null or "passed" or "failed")) continue;
                if (review is not null || build is not null && sample.Kind is ("backend" or "tests"))
                {
                    check = review is null ? "build" : build is null ? "review" : "build+review";
                    if (build == "failed" || issue || targets.TryGetValue(file, out var ok) && !ok || noFix && testing?.Outcome == TestingReport.Failed)
                        passed = false;
                    else if (clean && review?.Approved != false) passed = true;
                }
                else if (noFix && testing is { Scenarios.Count: > 0, Outcome: TestingReport.Passed or TestingReport.Failed })
                {
                    check = "app";
                    if (testing.Outcome == TestingReport.Failed) passed = false;
                    else if (clean) passed = true;
                }
            }
            // A joint build or approval says nothing about which executor got its own file right. A first-round
            // issue names one file, never evidence in favour of the others. Require an unchanged test with one target.
            if (check is null && targets.TryGetValue(file, out var tested))
            {
                passed = !issue && tested;
                check = "target";
            }
            else if (!single && issue)
            {
                passed = false;
                check = "issue";
            }
            if (passed.HasValue) answers[task.TaskKey] = sample with { FirstPass = passed, Check = $"{check}:{regime}" };
        }
    }

    private static Dictionary<string, bool> TargetChecks(IReadOnlyList<TaskResult> tasks, UnitTestRoundReport? first,
        UnitTestSession? session, bool clean)
    {
        var results = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (session is null || first is not { Round: 1, Ran: > 0, NotRunReason: null }) return results;
        foreach (var test in session.Active)
        {
            if (!session.Items.TryGetValue(test.Id, out var item) || item.Decision != PlanTests.Keep || item.BaselineUnavailable
                || session.Absent.Contains(test.Id) || session.Quarantine.ContainsKey(test.Id)
                || session.Baseline.GetValueOrDefault(test.Id) is not { Result: UnitTestResult.Passed, Flaky: false, Remembered: false, SkipReason: null }
                || UnitTestText.Lines(test.TargetFiles) is not [var path] || tasks.Any(t => RegressionLessons.SameFile(t.File, test.TestFile))
                || TestCommandResolver.SuiteFor(session.Suites, session.Project.RootPath, test.TestFile) is not { PerTestResults: true }) continue;
            var target = RegressionLessons.Normalize(path);
            if (first.Regressions.Contains(test.DisplayNumber) && session.Regressions.GetValueOrDefault(test.Id) is { FailedRound: 1 } failure
                && (failure.PassedRound == 2 || session.After.GetValueOrDefault(test.Id)?.Result == UnitTestResult.Failed)
                && RegressionLessons.SameFile(target, failure.File) && first.FixTargets.Any(f => RegressionLessons.SameFile(f, target)))
                results[target] = false;
            else if (clean && first.Passed > 0 && item.Verdict == UnitTestReportItem.Ok && session.Report.Rounds.Count == 1
                && session.After.GetValueOrDefault(test.Id) is { Result: UnitTestResult.Passed, Flaky: false, Remembered: false, SkipReason: null })
                results.TryAdd(target, true);
        }
        return results;
    }

    // Even a no-op produces a diff header. Only an actual addition or removal can earn a verdict.
    private static bool Edited(string? diff)
    {
        if (string.IsNullOrEmpty(diff)) return false;
        var block = diff.IndexOf("\n@@", StringComparison.Ordinal);
        return block >= 0 && (diff.IndexOf("\n+", block, StringComparison.Ordinal) >= 0 || diff.IndexOf("\n-", block, StringComparison.Ordinal) >= 0);
    }
}
