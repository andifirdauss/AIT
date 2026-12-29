using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Background;

// The two stores can be on different networks. A stalled server must not stop the other store's refresh.
public sealed class MemoryReplicaWorker(SwitchableShortMemoryStore shortStore, LongMemoryStore longStore,
    IActivityLogService activity, IEventBus events, ILogger<MemoryReplicaWorker> logger, ISidebarActivity sidebar) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        RefreshAsync("Short memory", SidebarOperation.SyncShortMemory, shortStore.SyncAsync,
            () => (shortStore.HasReplica, shortStore.RemoteConnected, shortStore.SyncConflicts), stoppingToken),
        RefreshAsync("Long memory", SidebarOperation.SyncLongMemory, longStore.SyncAsync,
            () => (longStore.HasReplica, longStore.RemoteConnected, longStore.SyncConflicts), stoppingToken));

    private async Task RefreshAsync(string level, SidebarOperation operation, Func<CancellationToken, Task> sync,
        Func<(bool Enabled, bool Online, int Conflicts)> status, CancellationToken stoppingToken)
    {
        var offline = false;
        var conflicts = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using (status().Enabled ? sidebar.Begin(SidebarArea.Memory, operation) : null)
                    await sync(stoppingToken);
                var current = status();
                if (current.Enabled && !current.Online && !offline)
                    activity.Warn("memory", Lang.T($"{level}: sinkronisasi tertunda. AIT memakai data lokal dan akan mencoba lagi. Periksa jaringan, VPN, atau izin akses.",
                        $"{level}: sync delayed. AIT is using local data and will retry. Check the network, VPN or access permissions."));
                if (current.Enabled && current.Online && offline)
                    activity.Info("memory", Lang.T($"{level}: koneksi pulih, sinkronisasi berlanjut.", $"{level}: connection restored, synchronization resumed."));
                if (current.Conflicts > 0 && current.Conflicts != conflicts)
                    activity.Warn("memory", Lang.T($"{level}: {current.Conflicts} konflik sinkronisasi. Versi lokal dan versi server tetap terpisah. Periksa sebelum menyatukan perubahan.",
                        $"{level}: {current.Conflicts} sync conflicts. Local and server versions remain separate. Review them before merging changes."));
                if (offline != (current.Enabled && !current.Online) || conflicts != current.Conflicts)
                    events.Publish(AppEvent.Create(AppEventTypes.MemoryChanged, new { id = (Guid?)null, action = "sync" }));
                offline = current.Enabled && !current.Online;
                conflicts = current.Conflicts;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Keep retries alive for provider/schema errors without logging connection strings or row contents.
                logger.LogError("{Level} replica sync failed ({Reason}).", level, ex.GetBaseException().GetType().Name);
            }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
