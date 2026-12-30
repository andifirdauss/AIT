using AIThread.Common.Entities;
using AIThread.Service.Verification;

namespace AIThread.Service.Orchestration;

public sealed partial class VerificationStage
{
    // Reuse the early review when the build compiled, including output-lock-only failures (Passed, not Succeeded).
    // Other failures may carry actionable diagnostics, so replace the early review with one that reads them.
    private async Task<ReviewResult> ReviewAfterBuildAsync(
        Task<ReviewResult>? earlyReview, CancellationTokenSource earlyReviewStop, AiNode reviewer, VerificationInput input, IReadOnlyList<PlanTask> tasks,
        IReadOnlyList<TaskResult> results, BuildResult? build, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        if (earlyReview is not null)
        {
            if (build is { Passed: true }) return await earlyReview;
            await earlyReviewStop.CancelAsync();
            try
            {
                await earlyReview;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Dropped on purpose.
            }
        }
        return await ReviewAsync(reviewer, input, tasks, results, build, recorder, progress, cancellationToken);
    }
}
