using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    public ScanJobDto Stop(Guid jobId)
    {
        lock (_gate)
        {
            var index = _jobs.FindIndex(j => j.Status.Id == jobId);
            if (index < 0)
                throw new AppValidationException(Lang.T("Pemindaian tidak ditemukan.", "Scan not found."));
            var job = _jobs[index];
            if (job.Status.State == "queued")
            {
                job = _jobs[index] = new Job(job.Status with { State = "stopped", FinishedAt = clock.GetUtcNow().UtcDateTime });
                Save();
            }
            else if (job.Status.State == "running")
            {
                job.Status = job.Status with { State = "stopping" };
                // Signal synchronously, run callbacks outside the lock. Only the worker disposes the source.
                job.CancelCallbacks = job.Cancellation!.CancelAsync();
            }
            return Describe(job.Status);
        }
    }
}
