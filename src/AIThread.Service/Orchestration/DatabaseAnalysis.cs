using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Service.Databases;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Orchestration;

internal static class DatabaseAnalysis
{
    private const int MinGroupSize = 5;
    private const int MaxGroups = 20;
    private const int MaxTables = 200;

    public static async Task<string> RunAsync(string tool, DatabaseTarget database, JsonObject args, IDatabaseQueryService queries,
        CancellationToken cancellationToken)
    {
        if (tool == PlannerTools.ListDatabaseTables)
        {
            var tables = await queries.ListTablesAsync(database, cancellationToken);
            if (tables.Count == 0) return "No visible tables or views.";
            var names = string.Join("\n", tables.Take(MaxTables).Select(table => SqlDialect.QuoteTable(database.Provider, table).ReplaceLineEndings(" ")));
            return tables.Count > MaxTables ? $"{names}\n(List limited to {MaxTables} tables and views.)" : names;
        }

        var name = PlannerToolRunner.Str(args, "table");
        var column = PlannerToolRunner.Str(args, "column");
        if (name is null || column is null) return "Error: table and column are required.";
        var tableName = SqlStatement.Classify($"SELECT * FROM {name}", database.Provider).Tables.FirstOrDefault();
        if (tableName is null) return "Error: pass a table name from list_database_tables.";
        return await ProfileAsync(database, tableName, column, queries, cancellationToken);
    }

    // The optional filter is assembled by AIT, never taken from tool arguments.
    internal static async Task<string> ProfileAsync(DatabaseTarget database, TableName table, string column,
        IDatabaseQueryService queries, CancellationToken cancellationToken, string? filter = null)
    {
        var tableSql = SqlDialect.QuoteTable(database.Provider, table);
        var columnSql = "t." + SqlDialect.Quote(database.Provider, column);
        var count = database.Provider == MemoryStoreProvider.SqlServer ? "COUNT_BIG(*)" : "COUNT(*)";
        var max = Math.Min(database.MaxRows, MaxGroups);
        var top = database.Provider == MemoryStoreProvider.SqlServer ? FormattableString.Invariant($"TOP ({max}) ") : string.Empty;
        var limit = database.Provider switch
        {
            MemoryStoreProvider.SqlServer => string.Empty,
            MemoryStoreProvider.Oracle => FormattableString.Invariant($" FETCH FIRST {max} ROWS ONLY"),
            _ => FormattableString.Invariant($" LIMIT {max}")
        };
        // These counts are generated only by AIT. Never treat a model-supplied SQL expression or alias as safe output.
        var where = filter is null ? string.Empty : $" WHERE {filter}";
        var sql = FormattableString.Invariant($"SELECT {top}{columnSql}, {count} FROM {tableSql} t{where} GROUP BY {columnSql} HAVING {count} >= {MinGroupSize} ORDER BY {count} DESC{limit}");
        var result = await queries.QueryAsync(database, sql, max, cancellationToken);
        if (result.Rows.Count == 0) return $"No groups with at least {MinGroupSize} rows.";
        var tokens = new DatabaseTokens(database);
        var text = new StringBuilder("| value token | occurrences |\n|---|---:|\n");
        foreach (var row in result.Rows)
        {
            if (long.TryParse(row[1].Text, NumberStyles.None, CultureInfo.InvariantCulture, out var occurrences) && occurrences >= MinGroupSize)
                text.Append("| ").Append(tokens.Of(row[0])).Append(" | ").Append(occurrences).Append(" |\n");
        }
        return text.Append($"Top {max} groups at most, ordered by count. Groups with fewer than {MinGroupSize} rows are not shown.").ToString();
    }
}
