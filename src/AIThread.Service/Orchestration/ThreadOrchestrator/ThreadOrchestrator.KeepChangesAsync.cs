using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private static string KeptChanges => Lang.T("Sisa tugas dibatalkan. Perubahan yang sudah dibuat tetap tersimpan.",
        "Remaining tasks cancelled. Existing changes were kept.");

    private async Task<Guid> KeepChangesAsync(Guid id, ThreadRequest request, CancellationToken token)
    {
        var registration = registry.TryRegister(id, token) ?? throw new AppValidationException(RetryReply.Unavailable);
        try
        {
            if (await RetryableSessionThreadAsync(request, token) != id) throw new AppValidationException(RetryReply.Unavailable);
            await using var db = await dbFactory.CreateDbContextAsync(token);
            var thread = await db.Threads.AsNoTracking().SingleAsync(t => t.Id == id, token);
            var recorder = new ThreadRecorder(dbFactory, eventBus, activityLog, thread, registry);
            await recorder.UpdateThreadAsync(t =>
            {
                t.Status = ThreadStatus.Cancelled;
                t.Error = KeptChanges;
                t.CompletedAt = DateTime.UtcNow;
            });
            recorder.Log(ActivityLevel.Info, KeptChanges);
            return id;
        }
        finally { registry.Complete(id, registration); }
    }
}
