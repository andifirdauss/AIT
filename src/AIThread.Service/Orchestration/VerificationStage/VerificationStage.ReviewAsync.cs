using AIThread.Common.Entities;
using AIThread.Service.Models;
using AIThread.Service.Verification;

namespace AIThread.Service.Orchestration;

public sealed partial class VerificationStage
{
    // A reviewer that cannot be reached or answers unreadably only costs the review, never the thread.
    private async Task<ReviewResult> ReviewAsync(
        AiNode reviewer, VerificationInput input, IReadOnlyList<PlanTask> tasks, IReadOnlyList<TaskResult> results, BuildResult? build,
        ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        try
        {
            var evidence = await ReviewEvidenceAsync(input.Scope, recorder, tasks, results, cancellationToken);
            var buildText = build is null ? null : secrets.RedactFile(".env", BuildReport.Format(build, input.Scope), input.Scope.Secrets.Keys);
            return await reviewerAgent.ReviewAsync(reviewer, secrets.Redact(input.Request.Prompt), input.Plan, tasks, results, buildText, cancellationToken,
                s => s.ReportAsync("Reviewer", recorder, progress, cancellationToken), evidence);
        }
        catch (NineRouterException ex)
        {
            return ReviewResult.Failed(ex.Message);
        }
    }
}
