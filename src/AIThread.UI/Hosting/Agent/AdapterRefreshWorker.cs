namespace AIThread.UI.Hosting.Agent;

// Only a running server may refresh adapters. Client commands, JSON output and failed starts stay untouched.
internal sealed class AdapterRefreshWorker(IHostApplicationLifetime lifetime, ILogger<AdapterRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stoppingToken);
        foreach (var adapter in SkillInstaller.CurrentUser().RefreshAdapters())
        {
            if (adapter.State is "absent" or "current" or "paused") continue;
            logger.Log(adapter.State == "updated" ? LogLevel.Information : LogLevel.Warning,
                "AIT {Cli}: {Message} {Rollback}", adapter.Cli, adapter.Message, adapter.RollbackCommand);
        }
    }
}
