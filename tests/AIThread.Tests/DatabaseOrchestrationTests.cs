using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

// change_database end to end: backup → dry test + restore test → the developer's card → the real change; Prod offers a
// local rehearsal first. The project database is a SQLite file, the planner is scripted.
public partial class DatabaseOrchestrationTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "aithread-tests", $"shop-{Guid.NewGuid():N}.db");

    public DatabaseOrchestrationTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        Exec("""
            CREATE TABLE Orders (Id INTEGER PRIMARY KEY, Email TEXT, Status TEXT NOT NULL);
            INSERT INTO Orders VALUES (1, 'ana@example.com', 'new');
            INSERT INTO Orders VALUES (2, 'budi@example.com', 'new');
            CREATE TABLE Logs (Line TEXT);
            """);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch (IOException) { }
    }

    private void Exec(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_file}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private string Statuses()
    {
        using var connection = new SqliteConnection($"Data Source={_file}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(Id || ':' || Status, ',') FROM (SELECT * FROM Orders ORDER BY Id)";
        return (string)command.ExecuteScalar()!;
    }

    private SaveProjectDatabaseRequest Connection(DatabaseEnvironment environment = DatabaseEnvironment.Dev, bool allowWrites = true, int maxRows = 50) =>
        new("shop", MemoryStoreProvider.Sqlite, null, null, _file, null, null, null, environment, maxRows, allowWrites, "orders of the shop");

    private async Task<ProjectDatabaseDto> AddDatabaseAsync(OrchestrationHarness harness, DatabaseEnvironment environment)
    {
        var service = harness.Service<IProjectDatabaseService>();
        var connection = await service.CreateAsync(Connection(environment));
        await service.SetSelectedAsync(harness.ProjectId, connection.Id, true);
        return connection;
    }

    private static string LastToolResult(ScriptedRouter router, int call) =>
        router.CallsTo(ScriptedAgent.Planner)[call].Messages.OfType<JsonObject>().Last(m => m["role"]?.GetValue<string>() == "tool")["content"]!.GetValue<string>();

    [Fact]
    public async Task A_dev_change_is_backed_up_dry_tested_and_runs_after_permission()
    {
        await using var harness = await CreateAsync();
        var connection = await AddDatabaseAsync(harness, DatabaseEnvironment.Dev);
        var otherProject = await AddProjectAsync(harness);
        var service = harness.Service<IProjectDatabaseService>();
        await service.SetSelectedAsync(otherProject, connection.Id, true);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ChangeDatabase, new { database = "shop", sql = "UPDATE Orders SET Status = 'cancelled' WHERE Id = 1", reason = "batalkan order 1" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Diubah.", Answer = "Order 1 dibatalkan." }));

        var (first, firstObserver) = await harness.RunAsync("Batalkan order 1", ThreadSource.ClaudeCode, "session-db");

        Assert.True(first.Status == ThreadStatus.AwaitingInput, firstObserver.Final);
        Assert.Contains("Dry test (rolled back): 1 row(s) affected", firstObserver.Final);
        Assert.Contains("Restore test: passed", firstObserver.Final);
        Assert.Contains("Izinkan sekali", firstObserver.Final);
        Assert.DoesNotContain("Latihan lokal", firstObserver.Final);
        Assert.Equal("1:new,2:new", Statuses());

        var (second, _) = await harness.RunAsync("1", ThreadSource.ClaudeCode, "session-db");

        Assert.Equal(ThreadStatus.Completed, second.Status);
        Assert.Equal("1:cancelled,2:new", Statuses());
        Assert.Contains("Committed: 1 row(s)", LastToolResult(router, 1));
        // Only the row the WHERE matches is backed up.
        Assert.Contains("hanya baris yang cocok dengan WHERE", firstObserver.Final);
        var backup = Assert.Single(await harness.Service<IProjectDatabaseService>().GetBackupsAsync(harness.ProjectId));
        Assert.Equal(1, backup.Rows);
        Assert.Equal(1, backup.AffectedRows);
        Assert.True(backup.FileExists);

        Assert.Empty(await service.GetBackupsAsync(otherProject));
        await Assert.ThrowsAsync<AppValidationException>(() => service.RestoreBackupAsync(otherProject, backup.Id));
        var restored = await service.RestoreBackupAsync(harness.ProjectId, backup.Id);
        Assert.True(restored.Success);
        Assert.Equal("1:new,2:new", Statuses());
    }

    [Fact]
    public async Task A_prod_change_offers_a_local_rehearsal_and_asks_again_before_running()
    {
        await using var harness = await CreateAsync();
        await AddDatabaseAsync(harness, DatabaseEnvironment.Prod);
        var router = harness.Router;
        var change = new { database = "shop", sql = "UPDATE Orders SET Status = 'paid' WHERE Status = 'new'", sqlite_sql = "UPDATE Orders SET Status = 'paid' WHERE Status = 'new'", reason = "tandai lunas" };
        router
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ChangeDatabase, change))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ChangeDatabase, change))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Diubah.", Answer = "Semua order lunas." }));

        var (first, firstObserver) = await harness.RunAsync("Tandai semua order baru lunas", ThreadSource.ClaudeCode, "session-prod");
        Assert.True(first.Status == ThreadStatus.AwaitingInput, firstObserver.Final);
        Assert.Contains("Latihan lokal dulu", firstObserver.Final);
        Assert.Contains("PROD", firstObserver.Final);
        Assert.DoesNotContain("Izinkan selalu", firstObserver.Final);

        var (second, secondObserver) = await harness.RunAsync("6", ThreadSource.ClaudeCode, "session-prod");
        Assert.Equal(ThreadStatus.AwaitingInput, second.Status);
        Assert.Contains("Rehearsal on a local SQLite copy", LastToolResult(router, 1));
        Assert.Contains("2 row(s) affected", LastToolResult(router, 1));
        Assert.Contains("Hasil latihan lokal", secondObserver.Final);
        Assert.DoesNotContain("6. **Latihan lokal dulu**", secondObserver.Final);
        Assert.Equal("1:new,2:new", Statuses());
        Assert.Empty(Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIThread", "db-rehearsal"), $"{first.ThreadId:N}.db"));

        var (third, _) = await harness.RunAsync("1", ThreadSource.ClaudeCode, "session-prod");
        Assert.Equal(ThreadStatus.Completed, third.Status);
        Assert.Equal("1:paid,2:paid", Statuses());
    }

    // The only limit is the disk: a backup that would leave less than the reserve free stops, leaves no file and no
    // record behind, and nothing is dry tested or executed.
    [Fact]
    public async Task A_backup_that_would_fill_the_disk_is_refused_and_leaves_nothing_behind()
    {
        var folder = Path.Combine(Path.GetTempPath(), "aithread-tests", $"disk-{Guid.NewGuid():N}");
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: services =>
            services.Configure<AIThread.Common.Options.AIThreadOptions>(o =>
            {
                o.Databases.Directory = folder;
                o.Databases.BackupFreeSpaceReserveMb = int.MaxValue;
            }));
        await harness.AddStandardNodesAsync();
        await AddDatabaseAsync(harness, DatabaseEnvironment.Dev);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ChangeDatabase, new { database = "shop", sql = "UPDATE Orders SET Status = 'x' WHERE Id = 1", reason = "ubah satu order" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Tidak bisa.", Answer = "Disk tidak cukup untuk backup." }));

        var (result, observer) = await harness.RunAsync("Ubah order 1", ThreadSource.ClaudeCode, "session-disk");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains("the backup failed, so nothing was run", LastToolResult(router, 1));
        Assert.Contains("not enough disk space", LastToolResult(router, 1));
        Assert.DoesNotContain("Izinkan sekali", observer.Final);
        Assert.Equal("1:new,2:new", Statuses());
        Assert.Empty(await harness.Service<IProjectDatabaseService>().GetBackupsAsync(harness.ProjectId));
        Assert.Empty(Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : []);
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    // An INSERT is backed up by the keys it adds: the restore deletes exactly those rows.
    [Fact]
    public async Task An_insert_is_restored_by_deleting_the_rows_it_added()
    {
        await using var harness = await CreateAsync();
        await AddDatabaseAsync(harness, DatabaseEnvironment.Dev);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ChangeDatabase, new { database = "shop", sql = "INSERT INTO Orders (Id, Status) VALUES (3, 'new')", reason = "order baru" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Ditambah.", Answer = "Order 3 ditambahkan." }));

        var (first, firstObserver) = await harness.RunAsync("Tambah order 3", ThreadSource.ClaudeCode, "session-insert");
        Assert.True(first.Status == ThreadStatus.AwaitingInput, firstObserver.Final);
        Assert.Contains("Restore test: passed", firstObserver.Final);

        await harness.RunAsync("1", ThreadSource.ClaudeCode, "session-insert");
        Assert.Equal("1:new,2:new,3:new", Statuses());

        var backup = Assert.Single(await harness.Service<IProjectDatabaseService>().GetBackupsAsync(harness.ProjectId));
        Assert.Equal(0, backup.Rows);
        var restored = await harness.Service<IProjectDatabaseService>().RestoreBackupAsync(harness.ProjectId, backup.Id);
        Assert.True(restored.Success, restored.Message);
        Assert.Equal(1, restored.Deleted);
        Assert.Equal("1:new,2:new", Statuses());
    }

    [Fact]
    public async Task A_table_without_primary_key_is_refused_before_any_card()
    {
        await using var harness = await CreateAsync();
        await AddDatabaseAsync(harness, DatabaseEnvironment.Dev);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ChangeDatabase, new { database = "shop", sql = "DELETE FROM Logs", reason = "bersihkan log" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Tidak bisa.", Answer = "Tabel Logs tidak punya primary key." }));

        var (result, _) = await harness.RunAsync("Hapus semua log", ThreadSource.ClaudeCode, "session-logs");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains("the backup failed, so nothing was run", LastToolResult(router, 1));
        Assert.Contains("no primary key", LastToolResult(router, 1));
        Assert.Empty(await harness.Service<IProjectDatabaseService>().GetBackupsAsync(harness.ProjectId));
    }

    [Fact]
    public async Task Planner_gets_tokenized_results_schema_and_derived_counts_but_no_raw_values()
    {
        Exec("""
            CREATE TABLE Samples (Category TEXT, Amount INTEGER);
            INSERT INTO Samples VALUES ('PrivateCategory', 873640019), ('PrivateCategory', 873640019), ('PrivateCategory', 873640019),
                ('PrivateCategory', 873640019), ('PrivateCategory', 873640019), ('HiddenSingleton', 9), (NULL, 0);
            """);
        await using var harness = await CreateAsync();
        var service = harness.Service<IProjectDatabaseService>();
        var connection = await service.CreateAsync(Connection(allowWrites: false, maxRows: 2));
        await service.SetSelectedAsync(harness.ProjectId, connection.Id, true);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ListDatabaseTables, new { database = "shop" }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.QueryDatabase, new { database = "shop", sql = "SELECT Category AS Label, Amount + 1, Amount, NULL, X'4142', '' FROM Samples ORDER BY Amount DESC", max_rows = 500 }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ProfileDatabaseColumn, new { database = "shop", table = "Samples", column = "Category" }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.QueryDatabase, new { database = "shop", sql = "SELECT missing FROM Samples" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Dianalisis.", Answer = "Profil data selesai." }));

        var (result, _) = await harness.RunAsync("Analisis data sampel", ThreadSource.ClaudeCode, "session-db-analysis");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains("\"Samples\"", LastToolResult(router, 1));
        var rows = LastToolResult(router, 2);
        var tokens = TokenPattern().Matches(rows).Select(match => match.Value).ToArray();
        Assert.Equal(10, tokens.Length);
        Assert.Equal(tokens[..5], tokens[5..]);
        Assert.Equal(5, tokens[..5].Distinct().Count());
        Assert.Contains("2 rows (more rows exist", rows);
        Assert.Contains("NULL", rows);
        Assert.DoesNotContain("873640019", rows);
        Assert.DoesNotContain("873640020", rows);
        Assert.DoesNotContain("Label", rows);
        var profile = LastToolResult(router, 3);
        Assert.Contains($"| {tokens[0]} | 5 |", profile);
        Assert.Single(TokenPattern().Matches(profile));
        Assert.DoesNotContain("PrivateCategory", string.Join('\n', rows, profile));
        Assert.DoesNotContain("HiddenSingleton", profile);
        Assert.Contains("details were withheld", LastToolResult(router, 4));
        Assert.DoesNotContain("missing", LastToolResult(router, 4));
    }

    [Fact]
    public async Task A_catalog_connection_can_be_selected_by_multiple_projects_without_sharing_access_or_tokens()
    {
        await using var harness = await CreateAsync();
        var service = harness.Service<IProjectDatabaseService>();
        var connection = await AddDatabaseAsync(harness, DatabaseEnvironment.Dev);
        var otherProject = await AddProjectAsync(harness);
        Assert.Empty(await service.GetTargetsAsync(otherProject));
        Assert.Equal(connection.Id, Assert.Single((await service.GetChoicesAsync(otherProject)).Catalog).Id);
        await Assert.ThrowsAsync<AppValidationException>(() => service.SetSelectedAsync(otherProject, Guid.NewGuid(), true));
        await service.SetSelectedAsync(otherProject, connection.Id, true);
        await service.SetSelectedAsync(otherProject, connection.Id, true);
        var primary = Assert.Single(await service.GetTargetsAsync(harness.ProjectId));
        var secondary = Assert.Single(await service.GetTargetsAsync(otherProject));
        var targets = harness.Service<IDatabaseQueryService>();
        var rows = await targets.QueryAsync(primary, "SELECT Email FROM Orders WHERE Id = 1", 1);
        var first = AIThread.Service.Databases.DatabaseToolText.Rows(rows, primary);
        var second = AIThread.Service.Databases.DatabaseToolText.Rows(rows, secondary);
        Assert.NotEqual(TokenPattern().Match(first).Value, TokenPattern().Match(second).Value);
        await Assert.ThrowsAsync<AppValidationException>(() => service.DeleteAsync(connection.Id));
        await service.SetSelectedAsync(harness.ProjectId, connection.Id, false);
        Assert.Empty(await service.GetTargetsAsync(harness.ProjectId));
        Assert.Equal(connection.Id, Assert.Single(await service.GetTargetsAsync(otherProject)).Id);
    }

    private static async Task<Guid> AddProjectAsync(OrchestrationHarness harness)
    {
        await using var db = await harness.CreateDbAsync();
        var project = new Project { Name = "Other", RootPath = harness.Project.Root + "-other" };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project.Id;
    }

    [GeneratedRegex(@"\bdb_[a-f0-9]{32}\b")]
    private static partial Regex TokenPattern();
}
