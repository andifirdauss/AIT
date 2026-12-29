using AIThread.Common.DTOs;
using AIThread.Service.CliBackend;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis
{
    public async Task ProcessAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in jobs.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                pending[job.Id] = MyTaskAnalysisState.Running;
                using var activity = sidebar?.Begin(SidebarArea.MyTasks, SidebarOperation.AnalyzeTask);
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                budget.CancelAfter(TimeSpan.FromSeconds(90));
                using var background = CliSlots.Background();
                await AnalyzeAsync(job, budget.Token);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("My Tasks analysis failed ({ErrorType}).", ex.GetType().Name);
                try { await tasks.SaveAnalysisAsync(job.Id, MyTaskAnalysisState.Failed, null, stoppingToken); }
                catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
                { logger.LogWarning("My Tasks analysis status could not be saved ({ErrorType}).", writeError.GetType().Name); }
            }
            finally { pending.TryRemove(job.Id, out _); }
        }
    }
}
