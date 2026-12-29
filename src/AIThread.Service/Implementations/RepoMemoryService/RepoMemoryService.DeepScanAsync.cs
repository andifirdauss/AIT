using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public Task<RepoMemoryStatusDto> DeepScanAsync(Guid projectId, CancellationToken cancellationToken) =>
        DeepScanAsync(projectId, null, cancellationToken);

    private async Task<RepoMemoryStatusDto> DeepScanAsync(Guid projectId, LearningPolicy? background, CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectId, cancellationToken)
            ?? throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        using var owner = background == null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await EnterScanAsync(slot, DeepScan, owner, cancellationToken);
        using var activity = sidebar?.Begin(SidebarArea.Memory, SidebarOperation.DeepScanRepository);
        if (owner != null) cancellationToken = owner.Token;
        var longConnection = memory.Connection;
        var binding = memory.BindingId;
        var businessConnection = business.Connection;
        try
        {
            if (background == null) discovery?.Schedule(projectId);
            else if (policies?.Get(projectId) != background) throw DraftChanged;
            var inspection = await InspectAsync(project, cancellationToken);
            if (inspection.Snapshot is not { } snapshot)
                throw new AppValidationException(inspection.BlockedReason ?? LocalCheckoutRequired);
            Checkpoint state;
            await slot.StateLock.WaitAsync(cancellationToken);
            try { state = await ReadStateAsync(project, cancellationToken); }
            finally { slot.StateLock.Release(); }

            if (state.Draft != null) throw DraftOpen;
            var scope = new WorkspaceScope(project.RootPath);
            if (background != null && state.Deep is { Complete: true } completed && completed.Snapshot == snapshot
                && completed.Policy == PolicyHash(scope) && state.Commit == snapshot.Commit && state.Ref == snapshot.Ref)
                return Status(project, inspection, state, slot) with { IsScanning = false, IsDeepScanning = false };
            var sources = await SourcesAsync(project.RootPath, snapshot.Commit, scope, cancellationToken);
            var progress = PlanDeepScan(snapshot, sources, state.Deep, scope);
            await ReuseTeamAsync(project, scope, progress, sources, true, cancellationToken);
            if (await IndexTechnicalAsync(project, snapshot, sources, scope, cancellationToken) && progress.Processed.Count < sources.Count
                && !await ai.IsAvailableAsync(cancellationToken))
            {
                state = state with { TechnicalOnly = snapshot };
                await CheckTargetAsync();
                await PersistAsync();
                return Status(project, inspection, state, slot) with { IsScanning = false, IsDeepScanning = false };
            }
            if ((progress.Published || progress.Complete) && state.Commit == snapshot.Commit && state.Ref == snapshot.Ref)
                return Status(project, inspection, state, slot) with { IsScanning = false, IsDeepScanning = false };

            // Hold the file lock only during atomic replacement: status remains readable during model calls.
            async Task PersistAsync()
            {
                await slot.StateLock.WaitAsync(cancellationToken);
                try { await WriteStateAsync(projectId, state, cancellationToken); }
                finally { slot.StateLock.Release(); }
            }

            async Task CheckTargetAsync()
            {
                var policy = SecretPolicy.Load(project.RootPath);
                if (background != null && policies?.Get(projectId) != background) throw DraftChanged;
                if (await GetProjectAsync(projectId, cancellationToken) != project || memory.BindingId != binding || memory.Connection != longConnection || business.Connection != businessConnection
                    || !scope.Secrets.Deny.SequenceEqual(policy.Deny) || !scope.Secrets.Allow.SequenceEqual(policy.Allow) || !scope.Secrets.Keys.SequenceEqual(policy.Keys))
                    throw new AppValidationException(Lang.T("Proyek atau penyimpanan berubah saat dipindai. Coba lagi.",
                        "The project or storage changed during the scan. Try again."));
            }

            var budget = background == null ? null : new LearningBudget(project.Id, background.DailyTokens, clock, _stateDirectory);
            state = state with { Deep = progress };
            await CheckTargetAsync();
            await PersistAsync();
            foreach (var batch in sources.Where(f => !progress.Processed.ContainsKey(f.Path)).Chunk(5))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var evidence = await ReadEvidenceAsync(project.RootPath, batch, scope, cancellationToken, deep: true);
                var paths = batch.Select(f => f.Path).ToArray();
                var batchState = progress.Partial is { } saved && saved.Files.SequenceEqual(paths)
                    ? saved : new PartialBatch(paths, 0, []);
                foreach (var excerpts in evidence.Skip(batchState.Completed).Chunk(5))
                {
                    await CheckTargetAsync();
                    var results = await AnalyzeAsync(project, snapshot, excerpts, cancellationToken, budget);
                    batchState.Observations.AddRange(results);
                    batchState = batchState with { Completed = batchState.Completed + excerpts.Length };
                    if (batchState.Completed < evidence.Count)
                    {
                        progress = progress with { Partial = batchState };
                        state = state with { Deep = progress };
                        await PersistAsync();
                    }
                }
                await CheckTargetAsync();
                progress.Observations.AddRange(batchState.Observations);
                progress = progress with { Partial = null };
                state = state with { Deep = progress };
                foreach (var file in batch)
                {
                    progress.Processed.Add(file.Path, file.Blob);
                    if (!evidence.Any(e => e.File == file)) progress.Skipped.Add(file.Path);
                }
                await PersistAsync();
            }

            state = await StageAsync(project, snapshot, state, progress.Observations,
                progress.Processed.Count - progress.Skipped.Count, sources, scope, true, cancellationToken);
            await CheckTargetAsync();
            await PersistAsync();
            state = await AutoReviewAsync(project, state, slot, cancellationToken);
            return Status(project, await InspectAsync(project, cancellationToken), state, slot) with { IsScanning = false, IsDeepScanning = false };
        }
        catch (MemoryAiUnavailableException)
        {
            throw new AppValidationException(Lang.T("Aktifkan node Tools, Wrapper, atau Planner sebelum memindai repo.",
                "Enable a Tools, Wrapper or Planner node before scanning the repository."));
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or AppValidationException))
        {
            logger.LogError(ex, "Deep repository scan failed for project {ProjectId}.", projectId);
            throw new AppValidationException(Lang.T("Pemindaian mendalam gagal. Lanjutkan dari checkpoint terakhir.",
                "Deep scan failed. Resume from the last checkpoint."));
        }
        finally
        {
            lock (slot)
            {
                slot.Background = null;
                Volatile.Write(ref slot.Scanning, 0);
                slot.Finished?.TrySetResult();
                slot.Finished = null;
            }
        }
    }
}
