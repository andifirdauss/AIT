using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class VerificationStage
{
    private static void ReportReview(ReviewResult review, int round, ThreadRecorder recorder)
    {
        if (review.Error is not null)
        {
            recorder.Log(ActivityLevel.Warning, Lang.T($"Reviewer putaran {round} gagal: {review.Error}", $"Reviewer round {round} failed: {review.Error}"));
            return;
        }

        if (review.Issues.Count == 0)
        {
            recorder.Log(ActivityLevel.Success, Lang.T($"Reviewer putaran {round}: disetujui. {review.Summary}", $"Reviewer round {round}: approved. {review.Summary}"));
            return;
        }

        recorder.Activity(Lang.T($"Menganalisis {review.Issues.Count} temuan", $"Analyzing {review.Issues.Count} findings"));
        recorder.Log(ActivityLevel.Warning, Lang.T($"Reviewer putaran {round}: {review.Issues.Count} masalah. {review.Summary}", $"Reviewer round {round}: {review.Issues.Count} issues. {review.Summary}"));
    }
}
