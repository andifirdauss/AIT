namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Keep notes about checks that could not run even when there are no test rows.
    private async Task<UnitTestReport?> FinishUnitTestsAsync(UnitTestSession unitTests, ThreadPlan plan, ExecutionSummary execution, ThreadRecorder recorder,
        CancellationToken cancellationToken)
    {
        await unitTestStage.FinishAsync(unitTests, plan, execution, recorder.Thread.Id, recorder, cancellationToken);
        var report = unitTests.Report;
        return report.Tests.Count > 0 || report.Restored.Count > 0 || report.Notes.Count > 0 ? report : null;
    }
}
