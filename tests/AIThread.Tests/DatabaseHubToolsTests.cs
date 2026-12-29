using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Common.Options;
using AIThread.Data.Memory;
using AIThread.Service.Databases;
using AIThread.Service.Orchestration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AIThread.Tests;

public sealed class DatabaseHubToolsTests : IDisposable
{
    private const string PrivateValue = "private-value@example.test";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aithread-tests", $"database-hub-{Guid.NewGuid():N}");
    private readonly DatabaseQueryService _queries = new(Options.Create(new AIThreadOptions()), NullLogger<DatabaseQueryService>.Instance);
    private readonly DatabaseTarget _database;

    public DatabaseHubToolsTests()
    {
        Directory.CreateDirectory(_folder);
        _database = Target("selected-shop", "private-connection-path.db", maxRows: 3);
        using var connection = new SqliteConnection(_database.Connection.BuildConnectionString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE "Order Items" ("Order" TEXT, Loose TEXT, Binary BLOB);
            CREATE TABLE Wide (Value TEXT);
            INSERT INTO "Order Items" VALUES
                ($value, 'safe', X'01'), ($value, 'safe', X'02'), ($value, 'safe', X'03'),
                ($value, 'safe', X'04'), ($value, 'safe', X'05'), ('unique-secret', 'safe', X'06');
            INSERT INTO Wide VALUES (zeroblob(1)), (hex(zeroblob(3000))), ('small-text');
            """;
        command.Parameters.AddWithValue("$value", PrivateValue);
        command.ExecuteNonQuery();
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Sample_and_profile_share_tokens_and_do_not_return_private_values()
    {
        var catalog = await RunAsync(DatabaseHubTools.ListTables, new { database = _database.Name });
        Assert.Contains("\"Order Items\"", catalog);
        var sample = await RunAsync(DatabaseHubTools.SampleDatabase,
            new { database = _database.Name, table = "\"Order Items\"", columns = new[] { "Order" }, max_rows = 200 });
        var profile = await RunAsync(DatabaseHubTools.ProfileColumn,
            new { database = _database.Name, table = "Order Items", column = "Order" });

        Assert.Contains("3 rows (more eligible rows exist)", sample);
        var token = new DatabaseTokens(_database).Of(Cell.From(PrivateValue));
        Assert.Contains(token, sample);
        Assert.Contains($"| {token} | 5 |", profile);
        Assert.DoesNotContain(PrivateValue, sample);
        Assert.DoesNotContain(PrivateValue, profile);
        Assert.DoesNotContain(new DatabaseTokens(_database).Of(Cell.From("unique-secret")), profile);
    }

    [Fact]
    public async Task Sample_omits_oversized_and_binary_cells_even_in_a_text_column()
    {
        var sample = await RunAsync(DatabaseHubTools.SampleDatabase,
            new { database = _database.Name, table = "Wide", columns = new[] { "Value" } });

        Assert.Contains("1 row,", sample);
        Assert.Contains(new DatabaseTokens(_database).Of(Cell.From("small-text")), sample);
        Assert.DoesNotContain("small-text", sample);
    }

    [Fact]
    public async Task Only_selected_project_aliases_are_visible_and_connection_failures_are_redacted()
    {
        var outside = Target("different-project", "another-private-path.db", maxRows: 3);
        var aliases = await RunAsync(DatabaseHubTools.ListDatabases, new { });
        Assert.Contains(_database.Name, aliases);
        Assert.Contains("read only", aliases);
        Assert.DoesNotContain(outside.Name, aliases);
        Assert.DoesNotContain("private-connection-path.db", aliases);
        Assert.DoesNotContain("private description", aliases);

        var rejected = await RunAsync(DatabaseHubTools.ListTables, new { database = outside.Name });
        Assert.StartsWith("Error: choose a selected database alias", rejected);

        var failure = await DatabaseHubTools.RunAsync(DatabaseHubTools.ListTables,
            JsonSerializer.SerializeToElement(new { database = outside.Name }), [outside], _queries, CancellationToken.None);
        Assert.Contains("details were withheld", failure);
        Assert.DoesNotContain("another-private-path.db", failure);
    }

    [Theory]
    [InlineData("Order Items WHERE 1=1", "Order", "table must be an exact table name")]
    [InlineData("Order Items; SELECT * FROM Wide", "Order", "table must be an exact table name")]
    [InlineData("Order Items", "order", "columns must be exact column names")]
    [InlineData("Order Items", "*", "columns must be exact column names")]
    [InlineData("Order Items", "Order AS secret", "columns must be exact column names")]
    [InlineData("Order Items", "Binary", "column types cannot be safely sampled")]
    public async Task Sample_refuses_non_catalog_identifiers_and_binary_columns(string table, string column, string error)
    {
        var result = await RunAsync(DatabaseHubTools.SampleDatabase,
            new { database = _database.Name, table, columns = new[] { column } });
        Assert.StartsWith("Error:", result);
        Assert.Contains(error, result);
        Assert.DoesNotContain(PrivateValue, result);
    }

    [Fact]
    public async Task Describe_lists_schema_without_suggesting_writes()
    {
        var result = await RunAsync(DatabaseHubTools.DescribeTable, new { database = _database.Name, table = "Order Items" });
        Assert.Contains("| Order |", result);
        Assert.DoesNotContain("change_database", result);
        Assert.DoesNotContain(PrivateValue, result);
    }

    private Task<string> RunAsync(string tool, object args) =>
        DatabaseHubTools.RunAsync(tool, JsonSerializer.SerializeToElement(args), [_database], _queries, CancellationToken.None);

    private DatabaseTarget Target(string alias, string file, int maxRows) => new(Guid.NewGuid(), Guid.NewGuid(), alias,
        new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(_folder, file), Options: "Pooling=False"),
        DatabaseEnvironment.Dev, maxRows, AllowWrites: true, Description: "private description");
}
