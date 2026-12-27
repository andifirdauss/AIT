using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<RepoDraftDto?> DraftAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (await GetProjectAsync(projectId, cancellationToken) is not { } project) return null;
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        await slot.StateLock.WaitAsync(cancellationToken);
        try
        {
            var state = await ReadStateAsync(project, cancellationToken);
            if (state.Draft is null) return null;
            await using var db = await memory.CreateAsync(cancellationToken);
            return (await PreviewAsync(project, state, db, cancellationToken)).Dto;
        }
        finally { slot.StateLock.Release(); }
    }
}
