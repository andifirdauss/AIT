using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    // Tujuan: memindahkan satu entri short memory ke long memory secara manual.
    // Edge case: operasi ditolak saat replika belum terhubung; short copy dipertahankan sampai sinkronisasi selesai.
    public async Task<bool> PromoteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        EnsureShortStore();
        var record = await shortStore.GetAsync(id);
        if (record is null) return false;

        if (shortStore.HasReplica && !shortStore.RemoteConnected || longStore.HasReplica && !longStore.RemoteConnected)
            throw new AppValidationException(Lang.T("Pemindahan menunggu koneksi. Memori tetap tersimpan di short memory lokal.",
                "Moving memory requires a connection. The local short memory is retained."));
        await InsertLongAsync(record, cancellationToken, promote: true);
        if (longStore.HasReplica)
        {
            await longStore.SyncAsync(cancellationToken);
            if (!longStore.RemoteConnected)
                throw new AppValidationException(Lang.T("Sinkronisasi belum selesai. Salinan short memory dipertahankan.",
                    "Sync is incomplete. The short memory copy has been retained."));
        }
        await shortStore.DeleteAsync(id);
        Publish("promoted", id);
        activityLog.Info("memory", Lang.T($"Memory '{record.Label}' dipindah ke long memory secara manual.", $"Memory '{record.Label}' moved to long memory manually."), record.SourceThreadId, record.ProjectId);
        return true;
    }
}
