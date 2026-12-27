using AIThread.Common.DTOs;
using AIThread.Common.Localization;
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
        if (Interlocked.CompareExchange(ref slot.Scanning, QuickScan, 0) != 0) throw ScanBusy;

        try
        {
            var inspection = await InspectAsync(project, cancellationToken);
            if (inspection.Snapshot is not { } snapshot)
                throw new AppValidationException(inspection.BlockedReason ?? LocalCheckoutRequired);
            Checkpoint state;
            await slot.StateLock.WaitAsync(cancellationToken);
            try { state = await ReadStateAsync(project, cancellationToken); }
            finally { slot.StateLock.Release(); }
            var status = Status(project, inspection, state, slot);
            if (!status.IsStale) return status with { IsScanning = false };

            var longConnection = memory.Connection;
            var businessConnection = business.Connection;
            var scope = new WorkspaceScope(project.RootPath);
            var sources = await SourcesAsync(project.RootPath, snapshot.Commit, scope, cancellationToken);
            // Give each candidate module one file before taking a second from any module. Keep model cost bounded.
            var selected = sources.GroupBy(f => CodeMapHeuristics.ModuleStem(f.Path) ?? Path.GetDirectoryName(f.Path) ?? "", StringComparer.OrdinalIgnoreCase)
                .SelectMany(g => g.OrderBy(f => f.Layer is null or AIThread.Common.Enums.MemoryLayer.Infra).ThenBy(f => f.Size)
                    .Select((file, index) => (file, index)))
                .OrderBy(f => f.index).Take(60).Select(f => f.file).ToArray();
            var evidence = await ReadEvidenceAsync(project.RootPath, selected, scope, cancellationToken);
            if (evidence.Count == 0) throw new AppValidationException(Lang.T("Tidak ada cuplikan kode yang bisa dipindai pada commit ini.",
                "This commit has no source excerpts eligible for scanning."));
            var observations = await AnalyzeAsync(project, snapshot, evidence, cancellationToken);
            if (observations.Count == 0) throw InvalidAnalysis();

            if (await GetProjectAsync(projectId, cancellationToken) != project || memory.Connection != longConnection || business.Connection != businessConnection)
                throw new AppValidationException(Lang.T("Proyek atau penyimpanan berubah saat dipindai. Coba lagi.", "The project or storage changed during the scan. Try again."));
            await SaveAsync(project, snapshot, observations, evidence.Count, sources.Count, cancellationToken);
            var current = await InspectAsync(project, cancellationToken);
            await slot.StateLock.WaitAsync(cancellationToken);
            try
            {
                state = state with
                {
                    Commit = snapshot.Commit,
                    Ref = snapshot.Ref,
                    ScannedAt = clock.GetUtcNow().UtcDateTime,
                    Findings = observations.SelectMany(o => o.Findings).ToArray(),
                    Deep = state.Deep is { Published: true } deep ? deep with { Published = false } : state.Deep
                };
                await WriteStateAsync(projectId, state, cancellationToken);
            }
            finally { slot.StateLock.Release(); }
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
