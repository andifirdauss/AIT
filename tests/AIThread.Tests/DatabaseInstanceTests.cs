using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data;
using AIThread.Data.Context;
using AIThread.Service.Background;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AIThread.Tests;

public class DatabaseInstanceTests
{
    [Fact]
    public async Task A_second_host_cannot_run_recovery_until_the_first_owner_disposes_its_session()
    {
        if (Environment.GetEnvironmentVariable("AIT_LIVE_SQLSERVER") != "1") return;
        var name = $"AitGuard_{Guid.NewGuid():N}";
        var host = Environment.GetEnvironmentVariable("AIT_LIVE_SQLSERVER_HOST") ?? @"(localdb)\MSSQLLocalDB";
        var connection = $"Server={host};Integrated Security=True;TrustServerCertificate=True;Pooling=False";
        IHost Create(int port) => new HostBuilder().ConfigureAppConfiguration(config => config.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = $"{connection};Database={name};Application Name=host{port}",
                ["AIThread:EmbeddedRedis:Enabled"] = "false",
                ["urls"] = $"http://localhost:{port}"
            })).ConfigureServices((context, services) =>
            {
                services.AddDataLayer(context.Configuration);
                services.AddSingleton<IThreadRegistry, ThreadRegistry>();
                services.AddSingleton<IPendingQuestionStore>(_ => new PendingQuestionStore(TimeProvider.System));
                services.AddSingleton<ISecretGuard>(TestSecrets.Guard());
                services.AddSingleton<IActivityLogQueue, ActivityLogQueue>();
                services.AddSingleton<IActivityLogService, ActivityLogService>();
                services.AddHostedService<ThreadLifecycleWorker>();
            }).Build();

        static AIThreadDbContext Database(IHost app) => app.Services.GetRequiredService<IDbContextFactory<AIThreadDbContext>>().CreateDbContext();
        try
        {
            using (var first = Create(5225))
            {
                await first.Services.InitializeDataLayerAsync();
                await first.StartAsync();
                await using var db = Database(first);
                db.Threads.AddRange(new ThreadRun { Status = ThreadStatus.Executing, Prompt = "Active" },
                    new ThreadRun { Status = ThreadStatus.AwaitingInput, Prompt = "Waiting" });
                await db.SaveChangesAsync();
                using var second = Create(6020);
                await Assert.ThrowsAsync<InstanceConflictException>(() => second.Services.InitializeDataLayerAsync());
                Assert.Equal([ThreadStatus.Executing, ThreadStatus.AwaitingInput],
                    await db.Threads.AsNoTracking().OrderBy(t => t.Prompt).Select(t => t.Status).ToListAsync());
                await first.StopAsync();
            }
            using var restarted = Create(6020);
            await restarted.Services.InitializeDataLayerAsync();
            await restarted.StartAsync();
            await using var reopened = Database(restarted);
            Assert.Equal(2, await reopened.Threads.CountAsync(t => t.Status == ThreadStatus.Cancelled && t.CompletedAt != null));
            await restarted.StopAsync();
        }
        finally
        {
            await using var master = new SqlConnection($"{connection};Database=master");
            await master.OpenAsync();
            using var drop = master.CreateCommand();
            drop.CommandText = $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}] END";
            await drop.ExecuteNonQueryAsync();
        }
    }
}
