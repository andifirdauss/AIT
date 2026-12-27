using Microsoft.Extensions.Logging;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Cache publikasi opsional. Kegagalan cache tidak boleh mengulang penulisan wiki yang telah berhasil.
    private async Task ShareAsync(RepoProject project, Checkpoint state, Draft draft, Guid binding, CancellationToken ct)
    {
        if (shared == null || policies?.Get(project.Id) is not { Share: true, Mode: not "observe" }
            || !secrets.Enabled || binding != memory.BindingId || state.Ref is null || state.Commit is null) return;
        var progress = draft.Deep ? state.Deep : state.Sample;
        if (progress == null || progress.Policy != draft.Policy) return;
        var accepted = state.Findings!.Where(f => f.State == "approve" && !f.Removal).ToArray();
        if (accepted.Any(f => !progress.Processed.ContainsKey(f.File))) return;
        var facts = accepted.Select(f => new SharedFinding(f.Module, f.Text, f.File, f.Line, progress.Processed[f.File],
            state.Ref, state.Commit)).ToArray();
        try
        {
            await shared.SaveAsync(project.Key, state.Ref, state.Commit, draft.Policy,
                draft.Deep ? SharedAnalyzer + ":deep" : SharedAnalyzer + ":quick", facts, ct);
        }
        catch (Exception e) when (e is System.Data.Common.DbException or Microsoft.EntityFrameworkCore.DbUpdateException
                                  or IOException or UnauthorizedAccessException or TimeoutException)
        {
            logger.LogWarning("Could not share the publication for {ProjectId} ({Kind}).", project.Id, e.GetType().Name);
        }
    }
}
