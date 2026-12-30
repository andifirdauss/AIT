using System.Diagnostics;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task<ThreadResult> FailAsync(ThreadRecorder recorder, ClientProgress progress, Stopwatch total, string message)
    {
        var reason = message + await RecoveryHintAsync(recorder.Thread);
        await FinishAsync(recorder, ThreadStatus.Failed, null, total, 0, null, reason);
        await progress.FinalAsync(Lang.T($"AIT gagal: {reason}", $"AIT failed: {reason}") +
            FinalReport.BusinessMemory(recorder.Investigation), CancellationToken.None);
        recorder.Log(ActivityLevel.Error, Lang.T($"Thread gagal: {message}", $"Thread failed: {message}"));
        return new ThreadResult(recorder.Thread.Id, ThreadStatus.Failed, progress.Transcript, TotalTokens(recorder.Thread));
    }
}
