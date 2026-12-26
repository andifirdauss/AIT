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
            if (!status.IsStale && status.BlockedReason is null) return null;
            await WriteStateAsync(project.Id, state with { LastOfferAt = now }, cancellationToken);
            return status.BlockedReason is { } blocked
                ? $"AIT: {project.Name} — {blocked}"
                : Lang.T($"AIT: Baseline memori dan wiki bisnis untuk {project.Name} belum ada atau tertinggal dari commit lokal. Untuk mengirim cuplikan kode yang sudah di-commit ke model AIT dan memperbarui keduanya, balas `pindai repo`.",
                    $"AIT: The memory and business wiki baseline for {project.Name} is missing or behind the local commit. To send committed code excerpts to the configured AI model and update both, reply `scan repo`.");
        }
        finally { slot.StateLock.Release(); }
    }
}
