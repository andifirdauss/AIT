using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    // Tujuan: memindahkan short memory yang melewati umur konfigurasi ke long memory.
    // Proses: menulis tujuan lebih dahulu, menyinkronkan replika, lalu menghapus salinan short yang aman dihapus.
    public async Task<int> ConsolidateAsync(CancellationToken cancellationToken = default)
    {
        if (!shortStore.IsConnected || longStore.HasReplica && !longStore.RemoteConnected) return 0;

        var cutoff = DateTime.UtcNow.AddHours(-options.Value.ShortMemoryHours);
        var due = await shortStore.GetCreatedBeforeAsync(cutoff);
        if (due.Count == 0 || shortStore.HasReplica && !shortStore.RemoteConnected) return 0;
        var moved = 0;
        var promoted = longStore.HasReplica ? new List<Guid>(due.Count) : null;
        foreach (var record in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Publish to the actual destination before deleting an entry shared through Redis.
                await InsertLongAsync(record, cancellationToken, promote: true);
                if (promoted is not null) promoted.Add(record.Id);
                else if (await shortStore.DeleteAsync(record.Id)) moved++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (StoreErrors.IsUnreachable(ex))
                {
                    // Every record would fail the same way; they stay in short memory until the next round.
                    LongStoreFailed(ex, $"Memory consolidation postponed ({due.Count - moved} due)");
                    break;
                }
                logger.LogWarning(ex, "Could not consolidate short memory {Id}", record.Id);
            }
        }

        if (promoted is { Count: > 0 })
        {
            // Keep the local short copy until long memory is readable locally too, even after an interrupted upload.
            await longStore.SyncAsync(cancellationToken);
            if (!longStore.RemoteConnected) return 0;
            foreach (var id in promoted)
                if (await shortStore.DeleteAsync(id)) moved++;
        }
        if (moved > 0)
        {
            Publish("consolidated", null);
            activityLog.Info("memory", Lang.T($"{moved} short memory (> {options.Value.ShortMemoryHours} jam) dipindah ke long memory.", $"{moved} short memories (> {options.Value.ShortMemoryHours} hours) moved to long memory."));
        }
        return moved;
    }
}
