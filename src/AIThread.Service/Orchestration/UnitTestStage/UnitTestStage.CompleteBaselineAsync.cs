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
        var selection = ThreadTestPolicy.IncludeRequested(session, plan, impact.Select(session, plan, modules, []));
        if (session.Relevant.Count == 0 && (plan.Tests?.New.Count ?? 0) == 0) return;

        var pending = selection.Tests.Where(t => !session.Baseline.ContainsKey(t.Id)).ToList();
        if (pending.Count > 0 && session.BaselineClosed && (plan.Tests?.New.Count ?? 0) == 0)
        {
            await progress.NoticeAsync(Lang.T($"Baseline tidak diketahui untuk {pending.Count} test: perubahan sudah dimulai.",
                $"Baseline unknown for {pending.Count} tests: changes have already started."), cancellationToken);
            return;
        }

        if (pending.Count > 0) recorder.Activity(Lang.T("Memeriksa kondisi awal unit test", "Checking the unit test baseline"));
        if (pending.Count > 0) await BaselineAsync(session, pending, recorder, cancellationToken, selection.Priority);

        session.Report.BaselineCached = session.Cached.Count;
    }
}
