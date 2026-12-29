using AIThread.Service.UnitTests;

namespace AIThread.Service.Orchestration;

public sealed partial class UnitTestStage
{
    // No progress lines: the planner's phase is on screen meanwhile. CompleteBaselineAsync reports the baseline.
    public void StartBaseline(UnitTestSession session, IReadOnlyCollection<string> files, IReadOnlyCollection<string> modules, ThreadRecorder recorder,
        CancellationToken cancellationToken)
    {
        if (!session.CanRun || session.BaselineClosed) return;
        // The prompt is not a change yet. Rank its existing scope without widening until the plan names actual files.
        var selection = new TestImpact(files).Select(session, null, modules, []);
        if (selection.Tests.Count == 0) return;
        session.BaselineRun = Task.Run(() => BaselineAsync(session, selection.Tests, recorder, cancellationToken, selection.Priority), CancellationToken.None);
    }
}
