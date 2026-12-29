using System.Data.Common;

namespace AIThread.Service.Databases;

public sealed partial class DatabaseQueryService
{
    public async Task<TableDescription> DescribeTableAsync(DatabaseTarget database, TableName table, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await OpenAsync(database, cancellationToken);
            var schema = await ReadSchemaAsync(connection, null, database, table, cancellationToken);
            var rows = await CountAsync(connection, null, SqlDialect.QuoteTable(database.Provider, table), null, cancellationToken);
            return new TableDescription(table, schema.Columns, rows);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or ArgumentException or FormatException or TimeoutException)
        {
            throw new DatabaseToolException("the table could not be described", ex);
        }
    }
}
