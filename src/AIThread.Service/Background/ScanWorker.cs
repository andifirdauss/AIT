using AIThread.Service.CliBackend;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Hosting;

namespace AIThread.Service.Background;

public sealed class ScanWorker(IScanQueue queue) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var background = CliSlots.Background();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
                await queue.RunNextAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The worker was waiting for a job when AIT stopped.
        }
        finally { queue.Shutdown(); }
    }
}
