using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static RepoMemoryStatusDto Status(RepoProject project, Inspection inspection, Checkpoint state, ScanSlot slot)
    {
        var snapshot = inspection.Snapshot;
        var mode = Volatile.Read(ref slot.Scanning);
        var deep = state.Deep?.Snapshot == snapshot ? state.Deep : null;
        return new RepoMemoryStatusDto(project.Id, project.Name, snapshot?.Commit ?? string.Empty, state.Commit,
            snapshot is not null && (snapshot.Commit != state.Commit || snapshot.Ref != state.Ref),
            mode != 0, state.ScannedAt)
        {
            BlockedReason = inspection.BlockedReason,
            DeepScanEligible = deep?.Eligible,
            DeepScanCompleted = deep?.Processed.Count ?? 0,
            DeepScanReused = deep?.Reused ?? 0,
            DeepScanPublished = deep?.Published == true,
            IsDeepScanning = mode == DeepScan,
            Findings = state.Findings?.Select(f => new RepoMemoryFindingDto(f.Id, f.Text, f.File, f.Line, f.Commit, f.Model,
                string.IsNullOrWhiteSpace(f.Confidence) ? "unknown" : f.Confidence, f.State)).ToArray() ?? []
        };
    }
}
