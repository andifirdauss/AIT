using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<RepoMemoryStatusDto> DeepScanAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectId, cancellationToken)
            ?? throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        if (Interlocked.CompareExchange(ref slot.Scanning, DeepScan, 0) != 0) throw ScanBusy;
        var longConnection = memory.Connection;
        var businessConnection = business.Connection;
        try
        {
            discovery?.Schedule(projectId);
            var inspection = await InspectAsync(project, cancellationToken);
            if (inspection.Snapshot is not { } snapshot)
                throw new AppValidationException(inspection.BlockedReason ?? LocalCheckoutRequired);
            Checkpoint state;
            await slot.StateLock.WaitAsync(cancellationToken);
            try { state = await ReadStateAsync(project, cancellationToken); }
            finally { slot.StateLock.Release(); }

            if (state.Draft != null) throw DraftOpen;
            var scope = new WorkspaceScope(project.RootPath);
            var sources = await SourcesAsync(project.RootPath, snapshot.Commit, scope, cancellationToken);
            if (await IndexTechnicalAsync(project, snapshot, sources, scope, cancellationToken) && !await ai.IsAvailableAsync(cancellationToken))
            {
                state = state with { TechnicalOnly = snapshot };
                await CheckTargetAsync();
                await PersistAsync();
                return Status(project, inspection, state, slot) with { IsScanning = false, IsDeepScanning = false };
            }
            var progress = PlanDeepScan(snapshot, sources, state.Deep, scope);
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
                if (await GetProjectAsync(projectId, cancellationToken) != project || memory.Connection != longConnection || business.Connection != businessConnection
                    || !scope.Secrets.Deny.SequenceEqual(policy.Deny) || !scope.Secrets.Allow.SequenceEqual(policy.Allow) || !scope.Secrets.Keys.SequenceEqual(policy.Keys))
                    throw new AppValidationException(Lang.T("Proyek atau penyimpanan berubah saat dipindai. Coba lagi.",
                        "The project or storage changed during the scan. Try again."));
            }

            state = state with { Deep = progress };
            await CheckTargetAsync();
            await PersistAsync();
            foreach (var batch in sources.Where(f => !progress.Processed.ContainsKey(f.Path)).Chunk(5))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var evidence = await ReadEvidenceAsync(project.RootPath, batch, scope, cancellationToken, deep: true);
                if (evidence.Count > 0) progress.Observations.AddRange(await AnalyzeAsync(project, snapshot, evidence, cancellationToken));
                await CheckTargetAsync();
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
        finally { Volatile.Write(ref slot.Scanning, 0); }
    }
}
