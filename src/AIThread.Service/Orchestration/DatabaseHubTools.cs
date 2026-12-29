using System.Data.Common;
using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Service.Databases;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Orchestration;

internal static class DatabaseHubTools
{
    internal const string ListDatabases = "ait_list_databases";
    internal const string ListTables = "ait_list_database_tables";
    internal const string DescribeTable = "ait_describe_database_table";
    internal const string ProfileColumn = "ait_profile_database_column";
    internal const string SampleDatabase = "ait_sample_database";

    private const int MaxTables = 200;
    private const int MaxColumns = 8;
    private const int DefaultRows = 10;
    private const int MaxRows = 20;
    private const int MaxCellBytes = 4096;

    internal static async Task<string> RunAsync(string tool, JsonElement args, IReadOnlyList<DatabaseTarget> targets,
        IDatabaseQueryService queries, CancellationToken ct)
    {
        if (tool == ListDatabases)
            return targets.Count == 0 ? "No databases are selected for this project."
                : DatabaseToolText.Databases(targets.Select(database => database with { AllowWrites = false, Description = null }).ToArray());
        if (tool is not (ListTables or DescribeTable or ProfileColumn or SampleDatabase)) return "Error: unknown Database Hub tool.";
        if (args.ValueKind != JsonValueKind.Object) return "Error: tool arguments must be an object.";

        var alias = ReadString(args, "database");
        if (alias is null && (tool == SampleDatabase || args.TryGetProperty("database", out _)))
            return "Error: database must be a database alias from ait_list_databases.";
        var database = alias is null ? (targets.Count == 1 ? targets[0] : null)
            : targets.FirstOrDefault(target => string.Equals(target.Name, alias, StringComparison.OrdinalIgnoreCase));
        if (database is null) return "Error: choose a selected database alias from ait_list_databases.";
        database = database with { AllowWrites = false };

        var tableArg = ReadString(args, "table");
        if (tool != ListTables && tableArg is null) return "Error: table is required; use ait_list_database_tables.";
        var requestedRows = DefaultRows;
        string[]? requestedColumns = null;
        if (tool == SampleDatabase)
        {
            requestedColumns = ReadColumns(args);
            if (requestedColumns is null) return $"Error: columns must contain 1–{MaxColumns} distinct exact column names.";
            if (args.TryGetProperty("max_rows", out var rows) &&
                (rows.ValueKind != JsonValueKind.Number || !rows.TryGetInt32(out requestedRows) || requestedRows <= 0))
                return "Error: max_rows must be a positive integer.";
        }
        var columnArg = ReadString(args, "column");
        if (tool == ProfileColumn && columnArg is null) return "Error: column must be an exact column name from ait_describe_database_table.";

        try
        {
            var catalog = await queries.ListTablesAsync(database, ct);
            var tables = catalog.Take(MaxTables);
            if (tool == ListTables)
            {
                if (catalog.Count == 0) return "No visible tables or views.";
                var names = string.Join('\n', tables.Select(table => HubTableName(database.Provider, table)));
                return catalog.Count > MaxTables ? $"{names}\n(List limited to {MaxTables} tables and views.)" : names;
            }

            var table = tables.FirstOrDefault(candidate => string.Equals(HubTableName(database.Provider, candidate), tableArg, StringComparison.Ordinal));
            if (table is null && catalog.Count <= MaxTables)
            {
                // A bare exact name is safe only when unambiguous in this database's catalog.
                foreach (var candidate in tables)
                {
                    if (candidate.Name != tableArg) continue;
                    if (table is not null) return "Error: table name is ambiguous; use the qualified name from ait_list_database_tables.";
                    table = candidate;
                }
            }
            if (table is null) return "Error: table must be an exact table name from ait_list_database_tables.";

            var columns = await queries.ReadTableColumnsAsync(database, table, ct);
            if (tool == DescribeTable) return DatabaseToolText.DescribeReadOnly(columns, database, HubTableName(database.Provider, table));
            if (tool == ProfileColumn)
            {
                var column = columns.FirstOrDefault(candidate => candidate.Name == columnArg);
                if (column is null) return "Error: column must be an exact column name from ait_describe_database_table.";
                var filter = CellFilter(database.Provider, column);
                if (filter is null) return "Error: this column type cannot be safely profiled.";
                return await DatabaseAnalysis.ProfileAsync(database, table, column.Name, queries, ct, filter);
            }

            return await SampleAsync(database, table, columns, requestedColumns!, requestedRows, queries, ct);
        }
        catch (Exception ex) when (ex is DatabaseToolException or DbException or InvalidOperationException or ArgumentException or
                                   FormatException or TimeoutException or OverflowException or NotSupportedException)
        {
            ct.ThrowIfCancellationRequested();
            return "Error: the database operation failed; details were withheld because they may contain private data.";
        }
    }

    private static string? ReadString(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { Length: > 0 } text ? text : null;

    private static string[]? ReadColumns(JsonElement args)
    {
        if (!args.TryGetProperty("columns", out var items) || items.ValueKind != JsonValueKind.Array ||
            items.GetArrayLength() is < 1 or > MaxColumns) return null;
        var names = new string[items.GetArrayLength()];
        var i = 0;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } name ||
                Array.IndexOf(names, name, 0, i) >= 0) return null;
            names[i++] = name;
        }
        return names;
    }

    // MySQL catalog schema is the database name; Oracle's is the account's current schema. Use them only internally.
    private static string HubTableName(MemoryStoreProvider provider, TableName table) =>
        provider is MemoryStoreProvider.MySql or MemoryStoreProvider.Oracle ? SqlDialect.Quote(provider, table.Name)
            : SqlDialect.QuoteTable(provider, table);

    private static string ColumnSql(MemoryStoreProvider provider, string name) => "t." + SqlDialect.Quote(provider, name);

    private static async Task<string> SampleAsync(DatabaseTarget database, TableName table, IReadOnlyList<SnapshotColumn> columns,
        string[] requested, int requestedRows, IDatabaseQueryService queries, CancellationToken ct)
    {
        var provider = database.Provider;
        var projections = new string[requested.Length];
        var filters = new string[requested.Length];
        for (var i = 0; i < requested.Length; i++)
        {
            var column = columns.FirstOrDefault(candidate => candidate.Name == requested[i]);
            if (column is null) return "Error: columns must be exact column names from ait_describe_database_table.";
            var filter = CellFilter(provider, column);
            if (filter is null) return "Error: one or more selected column types cannot be safely sampled.";
            projections[i] = ColumnSql(provider, column.Name);
            filters[i] = filter;
        }

        var max = Math.Min(database.MaxRows, Math.Min(MaxRows, requestedRows));
        // Read at most one additional row to indicate that the sample omitted eligible rows, without materializing its cells.
        var limit = max + 1;
        var top = provider == MemoryStoreProvider.SqlServer ? FormattableString.Invariant($"TOP ({limit}) ") : string.Empty;
        var tail = provider switch
        {
            MemoryStoreProvider.SqlServer => string.Empty,
            MemoryStoreProvider.Oracle => FormattableString.Invariant($" FETCH FIRST {limit} ROWS ONLY"),
            _ => FormattableString.Invariant($" LIMIT {limit}")
        };
        var sql = $"SELECT {top}{string.Join(", ", projections)} FROM {SqlDialect.QuoteTable(provider, table)} t WHERE {string.Join(" AND ", filters)}{tail}";
        return DatabaseToolText.Sample(await queries.QueryAsync(database, sql, max, ct), database);
    }

    // Only known scalar types cross the provider boundary. A SQL-side bound excludes extreme cells without hashing
    // a truncated prefix or reading the value into the process. SQLite also needs a per-value storage-class check.
    private static string? CellFilter(MemoryStoreProvider provider, SnapshotColumn column)
    {
        var sql = ColumnSql(provider, column.Name);
        var type = column.Type;
        var suffix = type.IndexOf('(');
        if (suffix >= 0) type = type[..suffix];
        type = type.Trim().ToLowerInvariant();
        if (provider == MemoryStoreProvider.Sqlite)
            return type is "blob" or "byte[]" ? null
                : FormattableString.Invariant($"({sql} IS NULL OR (typeof({sql}) <> 'blob' AND length(CAST({sql} AS BLOB)) <= {MaxCellBytes}))");

        var isText = type is "char" or "character" or "nchar" or "varchar" or "varchar2" or "nvarchar" or "nvarchar2" or
            "character varying" or "text" or "tinytext" or "mediumtext" or "longtext" or "citext" or "bpchar";
        var isScalar = type is "bool" or "boolean" or "bit" or "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or
            "real" or "float" or "double" or "double precision" or "decimal" or "numeric" or "number" or "money" or "smallmoney" or
            "binary_float" or "binary_double" or "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or
            "time" or "time with time zone" or "time without time zone" or "timestamp" or "timestamp with time zone" or
            "timestamp without time zone" or "timestamp with local time zone" or "uuid" or "uniqueidentifier" or "year";
        if ((!isText && !isScalar) || (provider == MemoryStoreProvider.SqlServer && type is ("timestamp" or "text")) ||
            (provider == MemoryStoreProvider.PostgreSql && type == "bit")) return null;
        if (!isText) return "1 = 1";
        var bytes = provider switch
        {
            MemoryStoreProvider.SqlServer => $"DATALENGTH({sql})",
            MemoryStoreProvider.PostgreSql => $"octet_length(CAST({sql} AS text))",
            MemoryStoreProvider.MySql => $"OCTET_LENGTH({sql})",
            MemoryStoreProvider.Oracle => $"LENGTHB({sql})",
            _ => throw new DatabaseToolException("Unsupported database engine.")
        };
        return FormattableString.Invariant($"({sql} IS NULL OR {bytes} <= {MaxCellBytes})");
    }
}
