using AIThread.Common.Enums;
using AIThread.Common.Localization;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    private void Warn(TeamSession session, Exception ex)
    {
        if (session.Warned) return;
        session.Warned = true;
        logger.LogWarning(ex, "Could not synchronize active team work for {ThreadId}", session.Id);
        session.Recorder.Log(ActivityLevel.Warning, Lang.T("Aktivitas tim tidak dapat disinkronkan. Periksa potensi benturan secara manual.",
            "Team activity could not be synchronized. Check for overlapping edits manually."));
    }
}
