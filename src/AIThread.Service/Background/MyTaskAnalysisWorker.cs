using AIThread.Service.Interfaces;
using Microsoft.Extensions.Hosting;

namespace AIThread.Service.Background;

public sealed class MyTaskAnalysisWorker(IMyTaskAnalysis analysis) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => analysis.ProcessAsync(stoppingToken);
}
