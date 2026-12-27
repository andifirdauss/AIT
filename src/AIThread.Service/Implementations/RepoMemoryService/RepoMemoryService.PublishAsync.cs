using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<RepoMemoryStatusDto> PublishAsync(Guid projectId, RepoDraftPublishRequest request, CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectId, cancellationToken) ?? throw DraftChanged;
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        if (Interlocked.CompareExchange(ref slot.Scanning, Reviewing, 0) != 0) throw ScanBusy;
        try
        {
            await slot.StateLock.WaitAsync(cancellationToken);
            try
            {
                var state = await ReadStateAsync(project, cancellationToken);
                if (state.Draft is not { } draft) throw DraftChanged;
                if (state.Findings!.Any(f => f.State is not ("approve" or "reject")))
                    throw new AppValidationException(Lang.T("Setujui atau tolak setiap temuan sebelum menerbitkan.", "Approve or reject each finding before publishing."));
                var binding = memory.BindingId;
                await using var db = await memory.CreateAsync(cancellationToken);
                var plan = await PreviewAsync(project, state, db, cancellationToken);
                if (plan.Dto.Version != request.Version || project != await GetProjectAsync(projectId, cancellationToken) || memory.BindingId != binding) throw DraftChanged;
                var publish = state.Findings!.Any(f => f.State == "approve");
                if (publish)
                {
                    if (plan.Dto.Stale || plan.Dto.ObserveOnly) throw DraftChanged;
                    using var language = Lang.Use(draft.Language);
                    await SaveAsync(project, state.Ref!, plan, db, cancellationToken);
                }
                state = state with { Draft = null, Commit = plan.Dto.Stale ? null : state.Commit,
                    Deep = draft.Deep && state.Deep != null ? state.Deep with { Published = publish } : state.Deep };
                await WriteStateAsync(projectId, state, cancellationToken);
                if (publish) await ShareAsync(project, state, draft, binding, cancellationToken);
                return Status(project, plan.Inspection, state, slot);
            }
            finally { slot.StateLock.Release(); }
        }
        finally { Volatile.Write(ref slot.Scanning, 0); }
    }
}
