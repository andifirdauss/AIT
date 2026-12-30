using System.Diagnostics;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    // No executor node and no global slot: a delete or move takes milliseconds.
    private async Task<TaskResult> RunFileOperationAsync(
        PlanTask task,
        ThreadTask entity,
        ExecutionRequest request,
        ThreadRecorder recorder,
        CancellationToken cancellationToken)
    {
        if (!request.Nested && recorder.Thread.RetryCount == 0) ThreadBenchmark.Current?.ExecutionStarted();
        var stopwatch = Stopwatch.StartNew();
        await recorder.UpdateTaskAsync(entity, e =>
        {
            e.Status = ThreadTaskStatus.Running;
            e.StartedAt = DateTime.UtcNow;
            e.FirstStartedAt ??= e.StartedAt;
        });

        ExecutorOutcome outcome;
        try
        {
            outcome = recorder.Workflow.DocumentationOnly
                ? new ExecutorOutcome(false, null, null, Lang.T("Permintaan dokumentasi tidak mengizinkan operasi berkas.", "A documentation-only request does not allow file operations."), 0, 0)
                : await fileOperations.RunAsync(task, request.Scope, request.Journal, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            outcome = new ExecutorOutcome(false, null, null, ex.Message, 0, 1);
        }

        stopwatch.Stop();
        return await FinishAsync(task, entity, outcome, stopwatch, recorder);
    }
}
