using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Closes the verification phase: "lolos setelah 1 putaran perbaikan".
    private static string VerificationClosing(VerificationReport report)
    {
        var fixRounds = report.Rounds.Count(r => r.FixTasks.Count > 0);
        return report.Outcome switch
        {
            VerificationReport.Passed => fixRounds == 0 ? Lang.T("lolos", "passed") : Lang.T($"lolos setelah {fixRounds} putaran perbaikan", fixRounds == 1 ? "passed after 1 fix round" : $"passed after {fixRounds} fix rounds"),
            VerificationReport.Failed => Lang.T("masih ada masalah", "issues remain"),
            _ => Lang.T("hasil tidak dapat dipastikan", "result could not be determined")
        };
    }
}
