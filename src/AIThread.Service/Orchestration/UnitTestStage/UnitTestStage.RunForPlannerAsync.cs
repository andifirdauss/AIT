using System.Text;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.UnitTests;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    public async Task<(string ForModel, string Headline)> RunForPlannerAsync(UnitTestSession session, IReadOnlyList<string> numbers, string? file, bool all, CancellationToken cancellationToken)
    {
        if (!session.CanRun)
            return ("Error: no test runner of this project can run on this machine: " + string.Join("; ", session.Report.Problems), Lang.T("🟡 tidak ada runner test yang bisa jalan", "🟡 no test runner that can run"));

        var normalized = file?.Trim().Replace('\\', '/').TrimStart('.', '/');
        var selected = all ? session.Active.ToList()
            : normalized is not null ? session.Active.Where(t => string.Equals(t.TestFile, normalized, StringComparison.OrdinalIgnoreCase)).ToList()
            : numbers.Select(n => UnitTestText.ParseNumber(n) is { } number ? session.ByNumber(number) : null).OfType<UnitTestCase>().Distinct().ToList();
        if (session.Absent.Count > 0) selected.RemoveAll(t => session.Absent.Contains(t.Id));
        if (selected.Count == 0)
            return ("Error: no active test of the catalog matches. Give numbers from \"# Unit tests\" (e.g. \"UT-0012\"), a registered test file, or all.",
                Lang.T("🟡 tidak ada test katalog yang cocok", "🟡 no matching catalog test"));

        if (session.BaselineRun is { } running) await running.WaitAsync(cancellationToken);
        var verdicts = new Dictionary<Guid, TestVerdict>();
        IReadOnlyList<SuiteRun> suites = [];
        long durationMs = 0;
        bool baseline;
        var reused = 0;
        await session.BaselineGate.WaitAsync(cancellationToken);
        try
        {
            var toRun = new List<UnitTestCase>();
            foreach (var test in selected)
            {
                // A cached historical baseline is not a new execution requested by the developer.
                if (!session.BaselineClosed && !session.Cached.ContainsKey(test.Id) && session.Baseline.TryGetValue(test.Id, out var verdict))
                {
                    verdicts[test.Id] = verdict;
                    reused++;
                }
                else toRun.Add(test);
            }
            if (toRun.Count > 0)
            {
                var execution = await executor.RunAsync(session.Project.RootPath, session.Suites, toRun, session.Timeout, retryFailures: false, cancellationToken);
                foreach (var (id, verdict) in execution.Verdicts) verdicts[id] = verdict;
                suites = execution.Suites;
                durationMs = execution.DurationMs;
                if (!session.BaselineClosed)
                    foreach (var (id, verdict) in execution.Verdicts)
                    {
                        session.Cached.TryRemove(id, out _);
                        session.Baseline[id] = verdict;
                    }
            }
            baseline = !session.BaselineClosed;
        }
        finally { session.BaselineGate.Release(); }

        var builder = new StringBuilder();
        var passed = selected.Count(t => verdicts[t.Id].Result == UnitTestResult.Passed);
        var failed = selected.Count(t => verdicts[t.Id].IsFailure);
        if (!baseline) builder.Append("Changes already started; these results are not a before-change baseline.\n");
        if (reused > 0) builder.Append($"Reused {reused} result(s) from this thread's before-change test runs.\n");
        if (suites.Count > 0) builder.Append($"Runner: {string.Join(", ", suites.Select(s => $"`{s.Display}`"))}.\n");
        builder.Append($"{selected.Count} test result(s): {passed} passed, {failed} failed, {selected.Count - passed - failed} skipped.\n");
        foreach (var test in selected)
        {
            var verdict = verdicts[test.Id];
            builder.Append($"- {test.DisplayNumber} \"{test.Title}\" ({test.TestFile}, {test.MethodName}): {verdict.Result.ToString().ToUpperInvariant()}");
            if (verdict.SkipReason is not null) builder.Append($" — {verdict.SkipReason}");
            builder.Append('\n');
            if (verdict.IsFailure && verdict.Message is not null) builder.Append("```\n").Append(UnitTestText.Clip(verdict.Message, MaxMessageChars * 2)).Append("\n```\n");
        }
        var skipped = selected.Count - passed - failed;
        var headline = (failed > 0 ? "🔴" : "✅") + Lang.T($" {selected.Count} test · {passed} lolos", $" {selected.Count} tests · {passed} passed") + (failed > 0 ? Lang.T($", {failed} gagal", $", {failed} failed") : string.Empty)
                       + (skipped > 0 ? Lang.T($", {skipped} dilewati", $", {skipped} skipped") : string.Empty)
                       + (reused > 0 ? Lang.T($" · {reused} dari baseline", $" · {reused} from baseline") : string.Empty)
                       + (suites.Count > 0 ? $" ({durationMs / 1000.0:0.0}s)" : string.Empty);
        return (builder.ToString(), headline);
    }
}
