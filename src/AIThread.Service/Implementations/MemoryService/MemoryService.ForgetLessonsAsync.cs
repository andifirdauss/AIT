using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    public async Task ForgetLessonsAsync(Guid threadId, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await longStore.CreateAsync(cancellationToken);
            var removed = await db.LongMemories.Where(m => m.Kind == MemoryKind.Lesson && m.SourceThreadId == threadId)
                .ExecuteDeleteAsync(cancellationToken);
            if (removed > 0) Publish("forgotten", null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LongStoreFailed(ex, "Could not withdraw the rolled-back thread's lessons");
            activityLog.Warn("memory", Lang.T("Perubahan dibatalkan, tetapi pelajaran di long memory belum bisa dihapus.",
                "Changes rolled back, but lessons could not be removed from long memory."), threadId);
        }
    }
}
