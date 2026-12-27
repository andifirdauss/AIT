namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    public void Shutdown()
    {
        lock (_gate)
        {
            _shutdown = true;
            var now = clock.GetUtcNow().UtcDateTime;
            var changed = false;
            for (var i = 0; i < _jobs.Count; ++i)
            {
                var status = _jobs[i].Status;
                if (status.State != "queued") continue;
                _jobs[i] = new Job(status with { State = "stopped", FinishedAt = now });
                changed = true;
            }
            if (changed) Save();
        }
    }
}
