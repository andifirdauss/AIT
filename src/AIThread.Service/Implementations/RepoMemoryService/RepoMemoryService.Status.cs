using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static RepoMemoryStatusDto Status(RepoProject project, Inspection inspection, Checkpoint state, ScanSlot slot)
    {
        var snapshot = inspection.Snapshot;
        var mode = Volatile.Read(ref slot.Scanning);
        var deep = state.Deep?.Snapshot == snapshot ? state.Deep : null;
        var quick = state.Sample is { Complete: false } sample && sample.Snapshot == snapshot ? sample : null;
        return new RepoMemoryStatusDto(project.Id, project.Name, snapshot?.Commit ?? string.Empty, state.Commit,
            snapshot is not null && (snapshot.Commit != state.Commit || snapshot.Ref != state.Ref),
            mode is QuickScan or DeepScan, state.ScannedAt)
        {
            BlockedReason = inspection.BlockedReason,
            QuickScanEligible = quick?.Eligible,
            QuickScanCompleted = quick?.Processed.Count ?? 0,
            UnchangedCount = state.UnchangedCount,
            AutomaticCount = state.Findings?.Count(f => f.Reason == "automatic") ?? 0,
            TechnicalOnly = snapshot != null && state.TechnicalOnly == snapshot,
            DeepScanEligible = deep?.Eligible,
            DeepScanCompleted = deep?.Processed.Count ?? 0,
            DeepScanReused = deep?.Reused ?? 0,
            DeepScanPublished = deep?.Published == true,
            DeepScanComplete = deep is { Published: true } or { Complete: true },
            HasDraft = state.Draft != null,
            PendingCount = state.Draft == null ? 0 : state.Findings!.Count(f => f.State is "pending" or "edit"),
            IsDeepScanning = mode == DeepScan,
            Findings = state.Findings?.Select(ToFinding).ToArray() ?? []
        };
    }
}
