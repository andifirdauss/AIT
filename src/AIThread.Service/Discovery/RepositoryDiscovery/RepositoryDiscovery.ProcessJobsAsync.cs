using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Logging;
using AIThread.Service.CliBackend;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task ProcessJobsAsync(CancellationToken ct)
    {
        await foreach (var job in _jobs.Reader.ReadAllAsync(ct))
        {
            var failed = false;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, job.Stop.Token);
            try
            {
                using var background = CliSlots.Background();
                using var activity = sidebar?.Begin(SidebarArea.Project, SidebarOperation.AnalyzeIntegrations);
                await InvestigateAsync(job, stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failed = true;
                log.LogWarning("Integration analysis failed for {ProjectId} ({Failure})", job.Id, ex.GetType().Name);
            }
            finally
            {
                await _gate.WaitAsync(CancellationToken.None);
                try
                {
                    if (_running.GetValueOrDefault(job.Id) == job)
                    {
                        _running.Remove(job.Id);
                        if (failed) _failures.Add(job.Id);
                        if (job.Again && !ct.IsCancellationRequested) Enqueue(job.Id, rescan: false);
                    }
                }
                finally { _gate.Release(); job.Stop.Dispose(); }
                events.Publish(AppEvent.Create(AppEventTypes.ProjectChanged, new { id = job.Id, action = "discovery" }));
            }
        }
    }
}
