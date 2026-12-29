using System.Text;
using AIThread.Common.Enums;
using AIThread.Data.Memory;

namespace AIThread.Service.Databases;

// Model-visible database text. Schema metadata is visible; database values are never rendered directly.
public static class DatabaseToolText
{
    public static string Databases(IReadOnlyList<DatabaseTarget> databases)
    {
        if (databases.Count == 0) return "This project has no databases set up (Project > Detail → Database).";
        var text = new StringBuilder("| name | engine | environment | changes | about |\n|---|---|---|---|---|\n");
        foreach (var db in databases)
        {
            var changes = !db.AllowWrites ? "read only" : db.IsProd ? "with approval, rehearsal suggested" : "with approval";
            text.Append("| ").Append(db.Name).Append(" | ").Append(MemoryStoreConnection.ProviderName(db.Provider)).Append(" | ").Append(db.Environment)
                .Append(" | ").Append(changes)
                .Append(" | ").Append(Escape(db.Description ?? string.Empty)).Append(" |\n");
        }
        return text.ToString();
    }

    public static string Rows(DbQueryResult result, DatabaseTarget database) => FormatRows(result, database, sample: false);

    internal static string Sample(DbQueryResult result, DatabaseTarget database) => FormatRows(result, database, sample: true);

    private static string FormatRows(DbQueryResult result, DatabaseTarget database, bool sample)
    {
        if (result.Columns.Count == 0) return "The statement returned no columns.";
        var tokens = new DatabaseTokens(database);
        var text = new StringBuilder("| ");
        // Some engines and expressions can produce column labels from values. Use ordinals, not provider labels.
        for (var i = 1; i <= result.Columns.Count; i++) text.Append('c').Append(i).Append(" |").Append(i == result.Columns.Count ? '\n' : ' ');
        text.Append('|');
        for (var i = 0; i < result.Columns.Count; i++) text.Append("---|");
        text.Append('\n');
        foreach (var row in result.Rows)
        {
            text.Append("| ");
            for (var i = 0; i < row.Length; i++)
            {
                if (i > 0) text.Append(" | ");
                text.Append(tokens.Of(row[i]));
            }
            text.Append(" |\n");
        }
        text.Append('\n').Append(result.Rows.Count).Append(result.Rows.Count == 1 ? " row" : " rows");
        if (result.Truncated) text.Append(sample ? " (more eligible rows exist)" : " (more rows exist: narrow the WHERE, aggregate, or raise max_rows)");
        text.Append($", {result.Elapsed.TotalMilliseconds:0} ms.");
        text.Append(sample
            ? "\nColumn positions follow the requested order. Non-NULL values are opaque tokens. Rows with binary or oversized values in the selected columns are omitted."
            : "\nColumn positions follow the SELECT list. Non-NULL values are opaque tokens: compare identical tokens, count occurrences, or use SQL GROUP BY and ORDER BY for comparisons. Tokens are not SQL literals and exact cell values are unavailable.");
        return text.ToString();
    }

    public static string Describe(TableDescription table, DatabaseTarget database)
    {
        var text = new StringBuilder($"Table {table.Table.Display} on {database.Name} ({MemoryStoreConnection.ProviderName(database.Provider)}), {table.RowCount} rows.\n\n");
        AppendColumns(text, table.Columns);
        if (table.PrimaryKey.Count == 0) text.Append("\nNo primary key: change_database cannot back this table up row by row, so it cannot change it.");
        return text.ToString();
    }

    internal static string DescribeReadOnly(IReadOnlyList<SnapshotColumn> columns, DatabaseTarget database, string tableName)
    {
        var text = new StringBuilder($"Table {tableName} on {database.Name} ({MemoryStoreConnection.ProviderName(database.Provider)}).\n\n");
        AppendColumns(text, columns);
        return text.ToString();
    }

    private static void AppendColumns(StringBuilder text, IReadOnlyList<SnapshotColumn> columns)
    {
        text.Append("| column | type | null | key | notes |\n|---|---|---|---|---|\n");
        foreach (var column in columns)
        {
            var notes = new List<string>();
            if (column.IsIdentity) notes.Add("identity");
            if (!column.Writable) notes.Add("computed");
            text.Append("| ").Append(Escape(column.Name)).Append(" | ").Append(Escape(column.Type)).Append(" | ").Append(column.AllowNull ? "yes" : "no")
                .Append(" | ").Append(column.IsKey ? "PK" : string.Empty).Append(" | ").Append(string.Join(", ", notes)).Append(" |\n");
        }
    }

    // The dry test as the developer and the model read it: rows affected, a sample of what changes, the restore test.
    public static string DryRun(DryRunResult dry, DatabaseTarget database)
    {
        var tokens = new DatabaseTokens(database);
        var text = new StringBuilder();
        text.Append($"Dry test (rolled back): {dry.Affected} row(s) affected, {dry.ChangedRows} row(s) differ.\n");
        foreach (var change in dry.Sample)
        {
            var key = string.Join("/", change.Key.Select(tokens.Of));
            var values = string.Join(", ", change.Values.Select(v =>
                $"{Escape(v.Column)}: {tokens.Of(v.Before)} → {tokens.Of(v.After)}"));
            text.Append($"- {change.Kind} key {key}: {values}\n");
        }
        if (dry.ChangedRows > dry.Sample.Count) text.Append($"- … and {dry.ChangedRows - dry.Sample.Count} more\n");
        text.Append(dry.RestoreVerified
            ? $"Restore test: passed ({dry.Restore.Updated} changed back, {dry.Restore.Inserted} inserted again, {dry.Restore.Deleted} deleted; the rows matched the backup).\n"
            : "Restore test: FAILED.\n");
        return text.ToString();
    }

    // The backup behind a change: what it covers, its size and how long it and the dry test took (the dry test is about
    // how long the real change holds its locks).
    public static string Backup(StoredBackup stored, DryRunResult dry)
    {
        var scope = stored.Snapshot.Header.Scope.Kind switch
        {
            BackupScopeKind.Rows => "the rows the WHERE matches",
            BackupScopeKind.Insert => "none yet: the keys of the new rows are recorded when it runs",
            _ => "the whole table"
        };
        var made = stored.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var tested = dry.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var held = dry.Hold.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        return $"Backup: {stored.Snapshot.Rows} row(s) ({scope}), {DiskSpace.Format(stored.Snapshot.Bytes)}, made in {made} s; the dry test took {tested} s " +
               $"(the real change holds its transaction about {held} s).\n";
    }

    private static string Escape(string text) => text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    public static string EnvironmentLabel(DatabaseEnvironment environment) => environment switch
    {
        DatabaseEnvironment.Prod => "PROD",
        DatabaseEnvironment.Staging => "Staging",
        _ => "Dev"
    };
}
