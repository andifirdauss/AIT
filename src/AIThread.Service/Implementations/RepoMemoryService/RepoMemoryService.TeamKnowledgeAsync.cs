using AIThread.Common.DTOs;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<TeamKnowledgeDto> TeamKnowledgeAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectId, cancellationToken) ?? throw DraftChanged;
        var empty = new TeamKnowledgeDto(false, false, memory.HasReplica && !memory.RemoteConnected, null, null, []);
        if (shared == null || !secrets.Enabled || policies?.Get(projectId).UseShared != true) return empty;
        var inspection = await InspectAsync(project, cancellationToken);
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        await slot.StateLock.WaitAsync(cancellationToken);
        Checkpoint state;
        try { state = await ReadStateAsync(project, cancellationToken); }
        finally { slot.StateLock.Release(); }
        var policy = !Directory.Exists(project.RootPath) && state.EvidencePolicy != null ? state.EvidencePolicy
            : PolicyHash(new WorkspaceScope(project.RootPath));
        var branch = inspection.Snapshot?.Ref ?? state.Ref ?? "";
        var head = inspection.Snapshot?.Commit;
        var binding = memory.BindingId;
        var facts = await shared.ReadAsync(project.Key, branch, head, policy, SharedAnalyzer + ":deep", cancellationToken);
        if (facts.Count == 0)
            facts = await shared.ReadAsync(project.Key, branch, head, policy, SharedAnalyzer + ":quick", cancellationToken);
        if (policies.Get(project.Id).UseShared != true || !secrets.Enabled || binding != memory.BindingId
            || project != await GetProjectAsync(project.Id, cancellationToken)) return empty;
        return new TeamKnowledgeDto(true, head != null, empty.Offline, facts.FirstOrDefault()?.Branch, facts.FirstOrDefault()?.Commit,
            facts.Select(f => new TeamKnowledgeItem(f.Module, f.Text, f.File, f.Line)).ToArray());
    }
}
