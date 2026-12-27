using AIThread.Service.Interfaces;
using Microsoft.Extensions.Hosting;

namespace AIThread.Service.Background;

public sealed class DiscoveryWorker(IRepositoryDiscovery discovery) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => discovery.RunAsync(stoppingToken);
}
