using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    private static void Validate(LearningPolicy policy)
    {
        if (policy.Mode is not ("manual" or "balanced" or "automatic" or "observe"))
            throw new AppValidationException(Lang.T("Pilih mode pembelajaran yang valid.", "Choose a valid learning mode."));
        if (policy.Mode == "manual" && policy.Background)
            throw new AppValidationException(Lang.T("Mode Manual tidak menjalankan pemindaian latar belakang.", "Manual mode does not allow background scans."));
        if (policy.Mode == "observe" && policy.Share)
            throw new AppValidationException(Lang.T("Mode Observasi tidak dapat membagikan temuan.", "Observe only cannot share findings."));
        if (policy.DailyTokens is < 1 or > 1_000_000)
            throw new AppValidationException(Lang.T("Batas harian harus 1–1.000.000 token.", "The daily limit must be 1–1,000,000 tokens."));
        if (policy.IntervalMinutes is < 5 or > 1_440)
            throw new AppValidationException(Lang.T("Interval harus 5–1.440 menit.", "The interval must be 5–1,440 minutes."));
    }
}
