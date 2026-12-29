using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Workspace;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<RepoMemoryStatusDto> ScanAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectId, cancellationToken)
            ?? throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        await EnterScanAsync(slot, QuickScan, null, cancellationToken);
        using var activity = sidebar?.Begin(SidebarArea.Memory, SidebarOperation.ScanRepository);

        try
        {
            var inspection = await InspectAsync(project, cancellationToken);
            if (inspection.Snapshot is not { } snapshot)
                throw new AppValidationException(inspection.BlockedReason ?? LocalCheckoutRequired);
            Checkpoint state;
            await slot.StateLock.WaitAsync(cancellationToken);
            try { state = await ReadStateAsync(project, cancellationToken); }
            finally { slot.StateLock.Release(); }
            if (state.Draft != null) throw DraftOpen;
            var status = Status(project, inspection, state, slot);
            if (!status.IsStale && state.EvidencePolicy == PolicyHash(new WorkspaceScope(project.RootPath)))
                return status with { IsScanning = false };

            var longConnection = memory.Connection;
            var binding = memory.BindingId;
            var businessConnection = business.Connection;
            var scope = new WorkspaceScope(project.RootPath);
            var sources = await SourcesAsync(project.RootPath, snapshot.Commit, scope, cancellationToken);
            // Give each candidate module one file before taking a second from any module. Keep model cost bounded.
            var selected = sources.GroupBy(f => CodeMapHeuristics.ModuleStem(f.Path) ?? Path.GetDirectoryName(f.Path) ?? "", StringComparer.OrdinalIgnoreCase)
                .SelectMany(g => g.OrderBy(f => f.Layer is null or AIThread.Common.Enums.MemoryLayer.Infra).ThenBy(f => f.Size)
                    .Select((file, index) => (file, index)))
                .OrderBy(f => f.index).Take(60).Select(f => f.file).ToArray();
            var policy = PolicyHash(scope);
            var progress = PlanDeepScan(snapshot, selected, state.Sample, scope);
            await ReuseTeamAsync(project, scope, progress, selected, false, cancellationToken);
            if (await IndexTechnicalAsync(project, snapshot, selected, scope, cancellationToken) && progress.Processed.Count < selected.Length
                && !await ai.IsAvailableAsync(cancellationToken))
            {
                await PersistAsync(state with { TechnicalOnly = snapshot });
                return status with { IsScanning = false, TechnicalOnly = true };
            }
            state = state with { Sample = progress };

            async Task PersistAsync(Checkpoint checkpoint)
            {
                if (await GetProjectAsync(projectId, cancellationToken) != project || memory.BindingId != binding || memory.Connection != longConnection
                    || business.Connection != businessConnection || PolicyHash(new WorkspaceScope(project.RootPath)) != policy)
                    throw new AppValidationException(Lang.T("Proyek atau penyimpanan berubah saat dipindai. Coba lagi.",
                        "The project or storage changed during the scan. Try again."));
                await slot.StateLock.WaitAsync(cancellationToken);
                try { await WriteStateAsync(projectId, checkpoint, cancellationToken); }
                finally { slot.StateLock.Release(); }
            }

            // Checkpoint hanya menyimpan analisis yang selesai, bukan teks file yang dikirim ke model.
            foreach (var batch in selected.Where(f => !progress.Processed.ContainsKey(f.Path)).Chunk(5))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var evidence = await ReadEvidenceAsync(project.RootPath, batch, scope, cancellationToken);
                if (evidence.Count > 0)
                    progress.Observations.AddRange(await AnalyzeAsync(project, snapshot, evidence, cancellationToken));
                foreach (var file in batch)
                {
                    progress.Processed.Add(file.Path, file.Blob);
                    if (!evidence.Any(e => e.File == file)) progress.Skipped.Add(file.Path);
                }
                if (progress.Processed.Count < selected.Length) await PersistAsync(state);
            }
            var inspected = progress.Processed.Count - progress.Skipped.Count;
            if (inspected == 0) throw new AppValidationException(Lang.T("Tidak ada cuplikan kode yang bisa dipindai pada commit ini.",
                "This commit has no source excerpts eligible for scanning."));
            if (progress.Observations.Count == 0 && policies?.Get(projectId).Mode is not ("balanced" or "automatic")) throw InvalidAnalysis();
            state = await StageAsync(project, snapshot, state, progress.Observations, inspected, sources, scope, false, cancellationToken);
            var current = await InspectAsync(project, cancellationToken);
            await PersistAsync(state);
            state = await AutoReviewAsync(project, state, slot, cancellationToken);
            return Status(project, current, state, slot) with { IsScanning = false };
        }
        catch (MemoryAiUnavailableException)
        {
            throw new AppValidationException(Lang.T("Aktifkan node Tools, Wrapper, atau Planner sebelum memindai repo.",
                "Enable a Tools, Wrapper or Planner node before scanning the repository."));
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or AppValidationException))
        {
            logger.LogError(ex, "Repository baseline could not be saved for project {ProjectId}.", projectId);
            throw new AppValidationException(Lang.T("Baseline repo tidak selesai disimpan. Checkpoint tidak berubah; coba lagi.",
                "The repository baseline was not fully saved. The checkpoint did not change; try again."));
        }
        finally { Volatile.Write(ref slot.Scanning, 0); }
    }
}
