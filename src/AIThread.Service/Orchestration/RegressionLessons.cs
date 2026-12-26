using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Common.Memory;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Security;
using AIThread.Service.UnitTests;

namespace AIThread.Service.Orchestration;

public static class RegressionLessons
{
    private const int MaxLessons = 5;

    public static IReadOnlyList<SaveMemoryRequest> Build(UnitTestSession session, ExecutionSummary execution,
        VerificationReport? verification, TestingReport? testing, ISecretGuard secrets)
    {
        if (session.Regressions.Count == 0 || session.Report is not { Outcome: UnitTestReport.Passed, TestOnly: false }
            || verification is null || !ChangeEvidence.HasPassingCheck(verification) || verification.Rounds[^1].Review is { Approved: false }
            || testing is not (null or { Outcome: TestingReport.Passed } or { Outcome: TestingReport.Skipped, Level: TestPlan.None })
            || !secrets.Enabled || session.Project.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(session.Project.Key)
            || execution.Results.Any(r => r.Status != ThreadTaskStatus.Succeeded)) return [];

        var lessons = new List<SaveMemoryRequest>();
        foreach (var test in session.Active)
        {
            if (session.Regressions.GetValueOrDefault(test.Id) is not { PassedRound: int passed } failure
                || passed != failure.FailedRound + 1 || test.Number <= 0 || test.ProjectKey != session.Project.Key
                || session.Quarantine.ContainsKey(test.Id) || session.Absent.Contains(test.Id)
                || !StablePass(session.Baseline.GetValueOrDefault(test.Id)) || !StablePass(session.After.GetValueOrDefault(test.Id))
                || session.Items.GetValueOrDefault(test.Id) is not { Verdict: UnitTestReportItem.Ok, Decision: PlanTests.Keep, BaselineUnavailable: false } item
                || item.Id != test.Id || item.Number != test.DisplayNumber || string.IsNullOrWhiteSpace(test.TestFile)
                || session.Report.Restored.Any(r => r.Number == test.DisplayNumber || SameFile(r.File, test.TestFile))
                || execution.Results.Any(r => SameFile(r.File, test.TestFile))) continue;

            var round = verification.Rounds.Find(r => r.Round == failure.FailedRound);
            if (round?.UnitTests is not { Failed: > 0 } failed || !failed.Regressions.Contains(test.DisplayNumber)
                || !failed.FixTargets.Any(f => SameFile(f, failure.File))
                || !verification.Rounds.Any(r => r.Round == passed && r.UnitTests is { Passed: > 0 } units && !units.Regressions.Contains(test.DisplayNumber))) continue;

            var file = Normalize(failure.File);
            if (Path.IsPathRooted(file) || file.Contains("../", StringComparison.Ordinal)
                || Clean(file, secrets, UnitTestCase.MaxPathLength) != file || !CodeMapHeuristics.IsMappable(file)
                || CodeMapHeuristics.Layer(file) is MemoryLayer.Test or MemoryLayer.Infra
                || session.Tests.Concat(session.NewTests).Any(t => SameFile(t.TestFile, file))) continue;

            // Bind the repair to this test's own triage target AND this round's actual verification task.
            var fix = execution.Results.FirstOrDefault(r => round.FixTasks.Contains(r.TaskKey) && SameFile(r.File, file));
            if (fix is null || !FinalReport.IsFixTask(fix.TaskKey) || !fix.TaskKey.StartsWith($"V{failure.FailedRound}-", StringComparison.OrdinalIgnoreCase)
                || !Edited(fix.Diff)) continue;
            var change = execution.Results.LastOrDefault(r => !FinalReport.IsFixTask(r.TaskKey) && SameFile(r.File, file));
            if (change is null || !Edited(change.Diff)) continue;

            var lesson = Describe(session.Project.ProjectId, test, file, failure, change, fix, secrets);
            if (lesson is null || lessons.Any(l => l.Description == lesson.Description)) continue;
            lessons.Add(lesson);
            if (lessons.Count == MaxLessons) break;
        }
        return lessons;
    }

    private static bool StablePass(TestVerdict? verdict) => verdict is
        { Result: UnitTestResult.Passed, Flaky: false, Remembered: false, SkipReason: null, Requirement: null };

    // DiffBuilder emits headers even for a no-op. Inspect only edit markers; never retain hunks.
    private static bool Edited(string? diff)
    {
        if (string.IsNullOrEmpty(diff)) return false;
        var block = diff.IndexOf("\n@@", StringComparison.Ordinal);
        return block >= 0 && (diff.IndexOf("\n+", block, StringComparison.Ordinal) >= 0 || diff.IndexOf("\n-", block, StringComparison.Ordinal) >= 0);
    }

    internal static string Normalize(string path)
    {
        var relative = path.Replace('\\', '/').Trim();
        return relative.StartsWith("./", StringComparison.Ordinal) ? relative[2..] : relative;
    }

    internal static bool SameFile(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static SaveMemoryRequest? Describe(Guid projectId, UnitTestCase test, string file, RegressionEvidence failure,
        TaskResult change, TaskResult fix, ISecretGuard secrets)
    {
        var title = Clean(test.Title, secrets, 140);
        var purpose = Clean(test.Purpose, secrets, 180) ?? Clean(test.Scenario, secrets, 180);
        var solution = Clean(fix.Summary, secrets, 240);
        if (title is null && purpose is null || solution is null) return null;
        var condition = title is null || title == purpose ? purpose : purpose is null ? title : $"{title} — {purpose}";
        var cause = Clean(failure.TriageReason, secrets, 180) ?? Clean(change.Summary, secrets, 180);
        if (cause is null) return null;
        var description = Lang.T(
            $"**{test.DisplayNumber}** · {condition}\n\nRegresi: baseline lolos, gagal di putaran {failure.FailedRound} setelah perubahan pada `{file}`.\n\nDugaan penyebab: {cause}\n\nPerbaikan pada `{file}`: {solution}\n\nTest yang sama lolos di putaran {failure.PassedRound} tanpa perubahan test.",
            $"**{test.DisplayNumber}** · {condition}\n\nRegression: passed at baseline, failed in round {failure.FailedRound} after a change to `{file}`.\n\nPossible cause: {cause}\n\nFix in `{file}`: {solution}\n\nThe same unchanged test passed in round {failure.PassedRound}.");

        var stem = Path.GetFileNameWithoutExtension(file);
        var module = MemoryLabels.Module(Clean(test.Module, secrets, MemoryLabels.MaxModuleLength))
            ?? CodeMapHeuristics.ModuleStem(file) ?? MemoryLabels.Module(stem);
        if (module is null) return null;
        var labels = MemoryLabels.SplitCsv(test.Keywords).Concat(MemoryLabels.SplitCsv(test.TargetSymbols))
            .Select(k => Clean(k, secrets, MemoryLabels.MaxKeywordLength));
        var keywords = MemoryLabels.Keywords(labels.Prepend(CodeMapHeuristics.FileStem(file)).Prepend(stem).Prepend(test.DisplayNumber)
            .Concat(MemoryLabels.Tokens(condition, 8)).Concat(MemoryLabels.Tokens($"{cause} {solution}", 8)));
        return new SaveMemoryRequest(MemoryType.Project, projectId, module, MemoryKind.Lesson, keywords, description,
            MemoryLabels.ParseLayers(test.Layers));
    }

    // Only short prose and labels, never failure messages, snippets, fenced output or vault identifiers.
    private static string? Clean(string? value, ISecretGuard secrets, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = secrets.Redact(value).Trim();
        if (text.Contains(SecretRules.PlaceholderPrefix, StringComparison.Ordinal) || text.IndexOfAny(['\r', '\n', '`', '{', '}', ';', '=', '<', '>', '|', '[', ']']) >= 0
            || text.StartsWith("@@", StringComparison.Ordinal) || text.StartsWith("---", StringComparison.Ordinal) || text.StartsWith("+++", StringComparison.Ordinal)) return null;
        return UnitTestText.Clip(text, max);
    }
}
