using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.UnitTests;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    public async Task CompleteBaselineAsync(UnitTestSession session, ThreadPlan plan, IReadOnlyCollection<string> modules, ThreadRecorder recorder,
        ClientProgress progress, CancellationToken cancellationToken)
    {
        if (!session.CanRun) return;
        if (session.BaselineRun is { } running) await running;

        // The plan names the files: the tests related to them, the tests it updates, never the ones it retires.
        var files = plan.Tasks.SelectMany(t => t.To is null ? [t.File] : new[] { t.File, t.To }).ToList();
        var impact = await ImpactAsync(session, files, cancellationToken);
        var selection = impact.Select(session, plan, modules, []);
        if (session.Relevant.Count == 0 && (plan.Tests?.New.Count ?? 0) == 0) return;

        var pending = selection.Tests.Where(t => !session.Baseline.ContainsKey(t.Id)).ToList();
        if (pending.Count > 0 && session.BaselineClosed && (plan.Tests?.New.Count ?? 0) == 0)
        {
            await progress.StepAsync(Lang.T($"🧪 Baseline tidak diketahui untuk {pending.Count} test: perubahan sudah dimulai.",
                $"🧪 Baseline unknown for {pending.Count} tests: changes have already started."), cancellationToken, hang: 3);
            return;
        }

        await progress.PhaseAsync("🧪", Lang.T($"Unit test · baseline · {session.Relevant.Count} test terkait", $"Unit test · baseline · {session.Relevant.Count} related tests"), cancellationToken);
        if (pending.Count > 0) await BaselineAsync(session, pending, recorder, cancellationToken, selection.Priority);

        session.Report.BaselineCached = session.Cached.Count;
        if (session.Relevant.Count == 0)
        {
            await progress.StepAsync(Lang.T("belum ada test terkait; test baru dari rencana dijalankan setelah build", "no related test yet; new tests from the plan run after the build"), cancellationToken, last: true);
            return;
        }
        var verdicts = session.Relevant.Select(id => session.Baseline.GetValueOrDefault(id)).OfType<TestVerdict>().ToList();
        var parts = new List<string> { Lang.T($"{session.Report.BaselineRan} dijalankan, {session.Report.BaselineCached} dari hasil sebelumnya", $"{session.Report.BaselineRan} run, {session.Report.BaselineCached} from earlier results") };
        parts.Add(Lang.T($"{verdicts.Count(v => v.Result == UnitTestResult.Passed)} lolos", $"{verdicts.Count(v => v.Result == UnitTestResult.Passed)} passed"));
        if (verdicts.Count(v => v.IsFailure) is > 0 and var failing) parts.Add(Lang.T($"{failing} sudah gagal sebelum perubahan", $"{failing} already failing before the change"));
        if (verdicts.Count(v => v.Result is UnitTestResult.Skipped or UnitTestResult.NotFound) is > 0 and var skipped) parts.Add(Lang.T($"{skipped} dilewati", $"{skipped} skipped"));
        var seconds = session.Report.BaselineRan > 0 ? $" ({session.Report.BaselineMs / 1000.0:0.0}s)" : string.Empty;
        if (session.BaselineClosed && pending.Count(t => !session.Baseline.ContainsKey(t.Id)) is > 0 and var unknown)
            parts.Add(Lang.T($"{unknown} baseline tidak diketahui", $"{unknown} unknown baselines"));
        await progress.StepAsync(string.Join(" · ", parts) + seconds, cancellationToken, last: true);
    }
}
