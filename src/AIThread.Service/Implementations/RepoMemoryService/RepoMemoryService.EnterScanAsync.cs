namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Only interactive scans may preempt learning. Wait for the last atomic write before resuming.
    private static async Task EnterScanAsync(ScanSlot slot, int mode, CancellationTokenSource? owner, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Task release;
            lock (slot)
            {
                if (Interlocked.CompareExchange(ref slot.Scanning, mode, 0) == 0)
                {
                    slot.Background = owner;
                    if (owner != null) slot.Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return;
                }
                if (owner != null || slot.Background == null) throw ScanBusy;
                release = slot.Finished!.Task;
                _ = slot.Background.CancelAsync();
            }
            await release.WaitAsync(ct);
        }
    }
}
