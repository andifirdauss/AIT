using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Memory;

public sealed partial class ModuleSummaryWriter
{
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        // Do not fold and delete facts against an offline or divergent snapshot.
        if (longStore.HasReplica && (!longStore.RemoteConnected || longStore.SyncConflicts > 0)) return 0;
        if (!await _gate.WaitAsync(TimeSpan.Zero, cancellationToken)) return 0;
        try
        {
            if (!await ai.IsAvailableAsync(cancellationToken)) return 0;

            await using var db = await longStore.CreateAsync(cancellationToken);
            var pending = await PendingAsync(db, withFacts: true, cancellationToken);
            TrackProgress(pending.Sum(p => p.Facts) + await ShortFactsAsync());
            if (pending.Count == 0) return 0;
            var withFacts = !pending.Any(p => p.Facts > 0) || await BackupAsync(cancellationToken);

            var taken = pending.Where(p => withFacts || p.Changes + p.ExtraSummaries > 0).Take(MaxModulesPerRun).ToList();
            var migrating = withFacts && taken.Any(p => p.Facts > 0);
            (_done, _total) = (0, taken.Count);
            var written = 0;
            var migrated = 0;
            foreach (var item in taken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _module = item.Module;
                if (migrating) PublishStatus();
                try
                {
                    // A fresh context per module: a failed save must not leave its changes tracked for the next one.
                    await using var moduleDb = await longStore.CreateAsync(cancellationToken);
                    if (await FoldAsync(moduleDb, item, withFacts, cancellationToken) is not { } folded)
                    {
                        logger.LogInformation("Summary of module {Module} ({Key}) not published this pass.", item.Module, item.Key);
                        continue;
                    }
                    written++;
                    migrated += folded.Facts;
                    var parts = new List<string>();
                    if (folded.Changes > 0) parts.Add(Lang.T($"{folded.Changes} catatan perubahan", $"{folded.Changes} change entries"));
                    if (folded.Facts > 0) parts.Add(Lang.T($"{folded.Facts} memory lama dimigrasi", $"{folded.Facts} old memories migrated"));
                    activityLog.Info("memory", Lang.T($"Ringkasan modul `{folded.Summary.Module}` ({folded.Summary.ProjectName ?? item.Key}) diperbarui", $"Module summary `{folded.Summary.Module}` ({folded.Summary.ProjectName ?? item.Key}) updated") +
                        (parts.Count > 0 ? $": {string.Join(", ", parts)}." : "."));
                    eventBus.Publish(AppEvent.Create(AppEventTypes.MemoryChanged, new { id = folded.Summary.Id, action = "summary" }));
                }
                catch (NineRouterException ex) when (ex.IsHealthBlocked || ex.IsProviderLoginRequired || ex.StatusCode is 401 or 403 or 429)
                {
                    _lastMessage = Lang.T("Ringkasan ditunda. Periksa kondisi model di menu Node.", "Summaries postponed. Check model health on the Node page.");
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (StoreErrors.IsUnreachable(ex)) throw;
                    // Another machine sharing the store may have written the same summary first: the next pass reads it.
                    logger.LogWarning(ex, "Could not update the summary of module {Module} ({Key}).", item.Module, item.Key);
                }
                finally
                {
                    _done++;
                }
            }

            _lastRunAt = DateTime.UtcNow;
            // Done: clears the count once nothing waits any more.
            if (migrating) TrackProgress((await PendingAsync(db, withFacts: true, cancellationToken)).Sum(p => p.Facts) + await ShortFactsAsync());
            if (migrated > 0) _lastMessage = Lang.T($"{migrated} memory lama dimigrasi ke ringkasan modul pada putaran terakhir.", $"{migrated} old memories migrated to module summaries in the last pass.");
            return written;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && (ex is MemoryAiUnavailableException || StoreErrors.IsUnreachable(ex)))
        {
            logger.LogInformation(ex, "Module summaries postponed.");
            _lastMessage = ex is MemoryAiUnavailableException
                ? Lang.T("Menunggu node Tools, Wrapper, atau Planner yang aktif.", "Waiting for an active Tools, Wrapper or Planner node.")
                : Lang.T("Long memory tidak dapat dihubungi; migrasi dilanjutkan putaran berikutnya.", "Long memory cannot be reached; the migration continues in the next pass.");
            return 0;
        }
        finally
        {
            var wasRunning = _total > 0;
            (_module, _done, _total) = (null, 0, 0);
            _gate.Release();
            if (wasRunning) PublishStatus();
        }
    }
}
