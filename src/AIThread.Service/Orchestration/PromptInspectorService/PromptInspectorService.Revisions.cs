using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    public async Task<PromptRevisionDto> CreateAsync(Guid nodeId, SavePromptRevisionRequest request, CancellationToken cancellationToken)
    {
        await NodeAsync(nodeId, cancellationToken);
        var label = request.Label?.Trim();
        var instructions = request.Instructions ?? string.Empty;
        if (string.IsNullOrEmpty(label))
            throw new AppValidationException(Lang.T("Nama revisi wajib diisi.", "A revision label is required."));
        if (label.Length > 80)
            throw new AppValidationException(Lang.T("Nama revisi maksimal 80 karakter.", "A revision label is at most 80 characters."));
        if (instructions.Length > MaxInstructions)
            throw new AppValidationException(Lang.T($"Instruksi tambahan maksimal {MaxInstructions} karakter.",
                $"Extra instructions are at most {MaxInstructions} characters."));
        var revision = new PromptRevisionDto(Guid.NewGuid(), label, instructions, clock.GetUtcNow());
        lock (_gate)
        {
            var entry = Snapshot(nodeId);
            if (entry.Revisions.Count >= MaxRevisions)
                throw new AppValidationException(Lang.T($"Maksimal {MaxRevisions} revisi per node. Hapus revisi lama.",
                    $"At most {MaxRevisions} revisions per node. Delete an old revision."));
            Save(nodeId, entry with { Revisions = [.. entry.Revisions, revision] });
        }
        return revision;
    }

    public async Task<Guid?> ActivateAsync(Guid nodeId, Guid? revision, CancellationToken cancellationToken)
    {
        await NodeAsync(nodeId, cancellationToken);
        lock (_gate)
        {
            var entry = Snapshot(nodeId);
            if (revision is { } id && id != Guid.Empty && entry.Revisions.All(r => r.Id != id))
                throw new AppValidationException(Lang.T("Revisi prompt tidak ditemukan pada node ini.", "Prompt revision not found on this node."));
            Save(nodeId, entry with { Active = revision });
        }
        return revision;
    }

    public async Task<bool> DeleteAsync(Guid nodeId, Guid revision, CancellationToken cancellationToken)
    {
        await NodeAsync(nodeId, cancellationToken);
        lock (_gate)
        {
            var entry = Snapshot(nodeId);
            if (entry.Active == revision)
                throw new AppValidationException(Lang.T("Revisi yang sedang aktif tidak dapat dihapus.",
                    "An active revision cannot be deleted."));
            var remaining = entry.Revisions.Where(r => r.Id != revision).ToArray();
            if (remaining.Length == entry.Revisions.Count) return false;
            Save(nodeId, entry with { Revisions = remaining });
        }
        return true;
    }
}
