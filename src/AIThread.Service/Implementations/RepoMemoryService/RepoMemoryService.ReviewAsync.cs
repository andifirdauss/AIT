using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<RepoDraftDto> ReviewAsync(Guid projectId, RepoDraftReviewRequest request, CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectId, cancellationToken) ?? throw DraftChanged;
        if (request.Ids is not { Length: > 0 } || request.Action is not ("approve" or "reject" or "edit"))
            throw new AppValidationException(Lang.T("Pilih temuan dan tindakan.", "Select findings and an action."));
        var text = request.Text?.Trim();
        if (request.Action == "edit" && (request.Ids.Length != 1 || string.IsNullOrEmpty(text) || text.Length > 800))
            throw new AppValidationException(Lang.T("Isi satu temuan dengan 1–800 karakter.", "Enter 1–800 characters for one finding."));
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        await slot.StateLock.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref slot.Scanning) != 0) throw ScanBusy;
            var state = await ReadStateAsync(project, cancellationToken);
            if (state.Draft is null) throw DraftChanged;
            await using var db = await memory.CreateAsync(cancellationToken);
            var plan = await PreviewAsync(project, state, db, cancellationToken);
            if (plan.Dto.Version != request.Version || ((plan.Dto.Stale || plan.Dto.ObserveOnly) && request.Action != "reject")) throw DraftChanged;
            var selected = request.Ids.ToHashSet();
            var updated = state.Findings!.Select(f =>
            {
                if (!selected.Remove(f.Id)) return f;
                if (f.Removal && request.Action == "edit") throw DraftChanged;
                return f with { State = request.Action, Reason = request.Action == "edit" ? "edit" : null, Verified = false, Text = request.Action == "edit"
                    ? secrets.Redact(text!.Replace('\n', ' ').Replace('\r', ' ')) : f.Text };
            }).ToArray();
            if (selected.Count > 0) throw DraftChanged;
            state = state with { Findings = updated };
            var next = await PreviewAsync(project, state, db, cancellationToken);
            await WriteStateAsync(projectId, state, cancellationToken);
            return next.Dto;
        }
        finally { slot.StateLock.Release(); }
    }
}
