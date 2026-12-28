using AIThread.Common.DTOs;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    // Called under _gate. Multiple changes during one model run require only one more pass.
    private void Enqueue(Guid id, DiscoveryAnalysisRequest? request = null, bool rescan = true)
    {
        if (_running.TryGetValue(id, out var job)) { job.Again = true; return; }
        _failures.Remove(id);
        job = new(id, request, new CancellationTokenSource()) { Rescan = rescan };
        _running.Add(id, job);
        _jobs.Writer.TryWrite(job);
    }
}
