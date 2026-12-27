using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<RepoMemoryFindingDto> ReviewFindingAsync(Guid projectId, Guid findingId, RepoMemoryFindingReviewRequest request,
        CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectId, cancellationToken)
            ?? throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
        var action = request.Action.Trim().ToLowerInvariant();
        if (action is not ("approve" or "reject" or "edit"))
            throw new AppValidationException(Lang.T("Aksi temuan tidak valid.", "Invalid finding action."));
        if (action == "edit" && string.IsNullOrWhiteSpace(request.Text))
            throw new AppValidationException(Lang.T("Teks temuan wajib diisi.", "Finding text is required."));
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        await slot.StateLock.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref slot.Scanning) != 0) throw ScanBusy;
            var state = await ReadStateAsync(project, cancellationToken);
            var finding = state.Findings?.FirstOrDefault(f => f.Id == findingId)
                ?? throw new AppValidationException(Lang.T("Temuan tidak ditemukan.", "Finding not found."));
            var updated = finding with
            {
                State = action,
                Text = action == "edit" ? secrets.Redact(request.Text!.Trim()) : finding.Text
            };
            var findings = state.Findings!.Select(f => f.Id == findingId ? updated : f).ToArray();
            await WriteStateAsync(projectId, state with { Findings = findings }, cancellationToken);
            return new RepoMemoryFindingDto(updated.Id, updated.Text, updated.File, updated.Line, updated.Commit, updated.Model,
                string.IsNullOrWhiteSpace(updated.Confidence) ? "unknown" : updated.Confidence, updated.State);
        }
        finally { slot.StateLock.Release(); }
    }
}
