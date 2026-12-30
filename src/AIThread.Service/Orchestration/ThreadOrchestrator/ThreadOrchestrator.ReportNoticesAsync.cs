using AIThread.Common.Localization;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task ReportNoticesAsync(ClientProgress progress, ThreadRecorder recorder, MemoryExtraction? memory, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;
        await progress.FinalAsync(FinalReport.BusinessMemory(recorder.Investigation), cancellationToken);
        if (memory is { Failed: true })
            await progress.FinalAsync(Lang.T("\n\nEkstraksi memori gagal.", "\n\nMemory extraction failed."), cancellationToken);
        var masked = secrets.TallyCount;
        if (masked == 0) return;
        var notice = Lang.T($"{masked} secret disamarkan sebelum dikirim ke model.",
            masked == 1 ? "1 secret masked before it reached the model." : $"{masked} secrets masked before they reached the model.");
        activityLog.Info("keamanan", notice, recorder.Thread.Id, recorder.Thread.ProjectId);
        await progress.FinalAsync("\n\n" + notice, cancellationToken);
    }
}
