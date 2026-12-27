namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<bool> CanLearnAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (policies?.Get(projectId).Background != true || await GetProjectAsync(projectId, cancellationToken) is not { } project)
            return false;
        var slot = _slots.GetOrAdd(projectId, static _ => new ScanSlot());
        if (Volatile.Read(ref slot.Scanning) != 0 || !Directory.Exists(project.RootPath)) return false;
        await slot.StateLock.WaitAsync(cancellationToken);
        try
        {
            if ((await ReadStateAsync(project, cancellationToken)).Draft != null) return false;
        }
        finally { slot.StateLock.Release(); }
        return (await InspectAsync(project, cancellationToken)).Snapshot != null;
    }
}
