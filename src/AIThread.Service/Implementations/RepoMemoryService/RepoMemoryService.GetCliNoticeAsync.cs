using AIThread.Common.Localization;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<string?> GetCliNoticeAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await GetProjectAsync(projectId, cancellationToken) is not { } project) return null;
        var slot = _slots.GetOrAdd(project.Id, static _ => new ScanSlot());
        await slot.StateLock.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref slot.Scanning) != 0) return null;
            var state = await ReadStateAsync(project, cancellationToken);
            var now = clock.GetUtcNow().UtcDateTime;
            if (state.LastOfferAt is { } last && now - last < OfferInterval) return null;
            var status = Status(project, await InspectAsync(project, cancellationToken), state, slot);
            if (!status.HasDraft && !status.IsStale && status.BlockedReason is null) return null;
            if (!status.HasDraft && policies?.Get(project.Id).Background == true && status.BlockedReason == null) return null;
            if (reminder != null && !await reminder.TryClaimAsync(cancellationToken)) return null;
            await WriteStateAsync(project.Id, state with { LastOfferAt = now }, cancellationToken);
            if (status.HasDraft) return Lang.T("AIT: Ada draf yang perlu ditinjau. Buka Memori → Kotak masuk pengetahuan untuk semua proyek.",
                "AIT: Drafts need review. Open Memory → Knowledge Inbox for all projects.");
            return status.BlockedReason is { } blocked
                ? $"AIT: {project.Name} — {blocked}"
                : Lang.T($"AIT: Untuk membuat draf memori dan wiki {project.Name} dari cuplikan commit lokal yang dikirim ke model AIT, balas `pindai repo`.",
                    $"AIT: To draft memory and wiki updates for {project.Name} by sending committed excerpts to the AIT model, reply `scan repo`.");
        }
        finally { slot.StateLock.Release(); }
    }
}
