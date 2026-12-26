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
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public class DatabaseInstanceTests
{
    [Theory]
    [InlineData(@"Data Source=(LOCALDB)\mssqllocaldb;Initial Catalog=AIThread;Integrated Security=true", true)]
    [InlineData(@"Server=(localdb)\MSSQLLocalDB;Database=custom;Trusted_Connection=true", false)]
    [InlineData(@"Server=(localdb)\Custom;Database=AIThread;Trusted_Connection=true", false)]
    [InlineData(@"Server=(localdb)\MSSQLLocalDB;Database=AIThread;Trusted_Connection=true;AttachDbFilename=C:\custom.mdf", false)]
    [InlineData("Server=server;Database=AIThread;Trusted_Connection=true", false)]
    public void Only_the_default_local_catalog_uses_managed_files(string connectionString, bool expected)
    {
        Assert.Equal(expected, LocalDbFiles.IsManaged(new SqlConnectionStringBuilder(connectionString)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalDB_creation_places_both_files_without_replacing_a_registered_database(bool existing)
    {
        if (Environment.GetEnvironmentVariable("AIT_LIVE_LOCALDB") != "1") return;
        using var workspace = new TempWorkspace();
        var directory = Path.Combine(workspace.Root, "sql test's folder");
        var expected = existing ? Path.Combine(workspace.Root, "legacy") : directory;
        var name = $"AitFiles_{Guid.NewGuid():N}";
        var connection = new SqlConnectionStringBuilder(DependencyInjection.DefaultConnectionString)
        {
            InitialCatalog = name, Pooling = false
        };
        var masterOptions = new SqlConnectionStringBuilder(connection.ConnectionString) { InitialCatalog = "master" };
        await using var master = new SqlConnection(masterOptions.ConnectionString);
        await master.OpenAsync();
        using var command = master.CreateCommand();
        try
        {
            var profile = Path.Combine(workspace.Root, "profile");
            if (existing) await LocalDbFiles.EnsureReadyAsync(connection, expected, profile, NullLogger.Instance, CancellationToken.None);
            await Task.WhenAll(
                LocalDbFiles.EnsureReadyAsync(connection, directory, profile, NullLogger.Instance, CancellationToken.None),
                LocalDbFiles.EnsureReadyAsync(connection, directory, profile, NullLogger.Instance, CancellationToken.None));

            command.CommandText = """
                SELECT f.physical_name, d.is_read_committed_snapshot_on FROM sys.master_files f
                JOIN sys.databases d ON d.database_id = f.database_id WHERE d.name = @name ORDER BY f.type
                """;
            command.Parameters.AddWithValue("@name", name);
            await using var files = await command.ExecuteReaderAsync();
            Assert.True(await files.ReadAsync());
            Assert.Equal(Path.Combine(expected, $"{name}.mdf"), files.GetString(0), ignoreCase: true);
            Assert.True(files.GetBoolean(1));
            Assert.True(await files.ReadAsync());
            Assert.Equal(Path.Combine(expected, $"{name}_log.ldf"), files.GetString(0), ignoreCase: true);
            Assert.False(await files.ReadAsync());
            if (existing) Assert.False(Directory.Exists(directory));
        }
        finally
        {
            command.Parameters.Clear();
            command.CommandText = $"IF DB_ID(N'{name}') IS NOT NULL DROP DATABASE [{name}];";
            await command.ExecuteNonQueryAsync();
        }
    }

    [Theory]
    [InlineData("first start")]
    [InlineData("busy")]
    [InlineData("occupied")]
    [InlineData("interrupted")]
    [InlineData("online before cleanup")]
    [InlineData("conflicting copy")]
    [InlineData("already offline")]
    public async Task LocalDB_update_moves_only_the_legacy_pair_and_preserves_rows(string scenario)
    {
        if (Environment.GetEnvironmentVariable("AIT_LIVE_LOCALDB") != "1") return;
        using var workspace = new TempWorkspace();
        var profile = Path.Combine(workspace.Root, "profile");
        var directory = Path.Combine(workspace.Root, "sql test's folder");
        var journal = Path.Combine(directory, ".relocation");
        var name = $"AitUpgrade_{Guid.NewGuid():N}";
        var data = name + ".mdf";
        var log = name + "_log.ldf";
        var source = Path.Combine(profile, data);
        var destination = Path.Combine(directory, data);
        var connection = new SqlConnectionStringBuilder(DependencyInjection.DefaultConnectionString)
        {
            InitialCatalog = name, Pooling = false
        };
        var masterOptions = new SqlConnectionStringBuilder(connection.ConnectionString) { InitialCatalog = "master" };
        await using var master = new SqlConnection(masterOptions.ConnectionString);
        await master.OpenAsync();
        using var command = master.CreateCommand();
        await using var client = new SqlConnection(connection.ConnectionString);
        using var query = client.CreateCommand();
        Task EnsureAsync(string folder) => LocalDbFiles.EnsureReadyAsync(connection, folder, profile, NullLogger.Instance, CancellationToken.None);
        async Task SqlAsync(string sql)
        {
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
        try
        {
            await EnsureAsync(profile);
            var unrelated = workspace.Write("profile/unrelated.mdf", "leave alone");
            await client.OpenAsync();
            query.CommandText = "CREATE TABLE Sample (Value int NOT NULL); INSERT Sample VALUES (42);";
            await query.ExecuteNonQueryAsync();
            query.CommandText = "SELECT Value FROM Sample";
            if (scenario == "busy")
            {
                await EnsureAsync(directory);
                Assert.Equal(42, await query.ExecuteScalarAsync());
                Assert.True(File.Exists(source));
                Assert.False(File.Exists(destination));
            }
            await client.CloseAsync();

            if (scenario == "occupied")
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(destination, "existing-file");
                await EnsureAsync(directory);
                Assert.Equal("existing-file", File.ReadAllText(destination));
                Assert.True(File.Exists(source));
                Assert.False(Directory.Exists(journal));
                File.Delete(destination);
            }
            if (scenario is "interrupted" or "online before cleanup" or "conflicting copy" or "already offline")
            {
                await SqlAsync($"ALTER DATABASE [{name}] SET OFFLINE WITH NO_WAIT;");
                if (scenario is "interrupted" or "online before cleanup")
                {
                    Directory.CreateDirectory(journal);
                    File.Copy(source, destination);
                    await SqlAsync($"ALTER DATABASE [{name}] MODIFY FILE (NAME = N'{name}', FILENAME = {LocalDbFiles.Literal(destination)});");
                    if (scenario == "online before cleanup")
                    {
                        var logDestination = Path.Combine(directory, log);
                        File.Copy(Path.Combine(profile, log), logDestination);
                        await SqlAsync($"ALTER DATABASE [{name}] MODIFY FILE (NAME = N'{name}_log', FILENAME = {LocalDbFiles.Literal(logDestination)});");
                        await SqlAsync($"ALTER DATABASE [{name}] SET ONLINE;");
                    }
                    else File.WriteAllText(Path.Combine(journal, log + ".part"), "partial-copy");
                }
                else if (scenario == "conflicting copy")
                {
                    Directory.CreateDirectory(journal);
                    File.WriteAllText(destination, "not-a-copy");
                    await Assert.ThrowsAsync<InvalidOperationException>(() => EnsureAsync(directory));
                    Assert.Equal("not-a-copy", File.ReadAllText(destination));
                    Assert.True(File.Exists(source));
                    Assert.True(File.Exists(Path.Combine(profile, log)));
                    File.Delete(destination);
                }
                else
                {
                    await EnsureAsync(directory);
                    command.CommandText = $"SELECT state_desc FROM sys.databases WHERE name = N'{name}';";
                    Assert.Equal("OFFLINE", await command.ExecuteScalarAsync());
                    Assert.False(Directory.Exists(journal));
                    await SqlAsync($"ALTER DATABASE [{name}] SET ONLINE;");
                }
            }

            await Task.WhenAll(EnsureAsync(directory), EnsureAsync(directory));
            await client.OpenAsync();
            Assert.Equal(42, await query.ExecuteScalarAsync());
            Assert.False(File.Exists(source));
            Assert.False(File.Exists(Path.Combine(profile, log)));
            Assert.True(File.Exists(destination));
            Assert.True(File.Exists(Path.Combine(directory, log)));
            Assert.False(Directory.Exists(journal));
            Assert.Equal("leave alone", File.ReadAllText(unrelated));
        }
        finally
        {
            await client.CloseAsync();
            await SqlAsync($"IF DB_ID(N'{name}') IS NOT NULL DROP DATABASE [{name}];");
        }
    }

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
