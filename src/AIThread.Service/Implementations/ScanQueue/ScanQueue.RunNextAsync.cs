using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    public async Task RunNextAsync(CancellationToken stoppingToken)
    {
        await _ready.Reader.ReadAsync(stoppingToken);
        Job job;
        ScanJobDto running;
        CancellationTokenSource cancellation;
        lock (_gate)
        {
            stoppingToken.ThrowIfCancellationRequested();
            var index = _jobs.FindIndex(j => j.Status.State == "queued");
            if (index < 0) return; // The last queued scan was stopped before the worker woke up.
            job = _jobs[index];
            cancellation = job.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            running = job.Status = job.Status with { State = "running", StartedAt = clock.GetUtcNow().UtcDateTime };
            if (_jobs.FindIndex(index + 1, j => j.Status.State == "queued") >= 0) _ready.Writer.TryWrite(true);
            Save();
        }

        using (cancellation)
        using (Lang.Use(job.Language))
        {
            var state = "failed";
            var projectId = running.ProjectId;
            try
            {
                // Do not silently switch repositories when the registered path or project key changed in the queue.
                if (await GetTargetAsync(projectId, cancellation.Token) == job.Target)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (running.Mode == "deep") await scans.DeepScanAsync(projectId, cancellation.Token);
                    else await scans.ScanAsync(projectId, cancellation.Token);
                    state = "completed";
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                state = "stopped";
            }
            catch (Exception ex)
            {
                // Isolate failed jobs. Model, Git and provider errors can contain paths or credentials.
                logger.LogWarning("Scan {JobId} failed ({ErrorType}).", running.Id, ex.GetType().Name);
            }
            lock (_gate)
            {
                _jobs[_jobs.IndexOf(job)] = new Job(running with { State = state, FinishedAt = clock.GetUtcNow().UtcDateTime });
                Save();
            }
            if (job.CancelCallbacks is not null)
            {
                try { await job.CancelCallbacks; }
                catch (AggregateException ex) { logger.LogWarning("Scan cancellation raised {Count} errors.", ex.InnerExceptions.Count); }
            }
        }
    }
}
