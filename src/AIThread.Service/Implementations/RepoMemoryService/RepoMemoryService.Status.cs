using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static RepoMemoryStatusDto Status(RepoProject project, Inspection inspection, Checkpoint state, ScanSlot slot)
    {
        var snapshot = inspection.Snapshot;
        return new RepoMemoryStatusDto(project.Id, project.Name, snapshot?.Commit ?? string.Empty, state.Commit,
            snapshot is not null && (snapshot.Commit != state.Commit || snapshot.Ref != state.Ref),
            Volatile.Read(ref slot.Scanning) != 0, state.ScannedAt)
        {
            BlockedReason = inspection.BlockedReason,
            Findings = state.Findings?.Select(f => new RepoMemoryFindingDto(f.Id, f.Text, f.File, f.Line, f.Commit, f.Model,
                string.IsNullOrWhiteSpace(f.Confidence) ? "unknown" : f.Confidence, f.State)).ToArray() ?? []
        };
    }
}
