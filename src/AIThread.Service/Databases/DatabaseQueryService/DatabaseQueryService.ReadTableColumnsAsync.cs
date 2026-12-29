using System.Data.Common;

namespace AIThread.Service.Databases;

public sealed partial class DatabaseQueryService
{
    public async Task<IReadOnlyList<SnapshotColumn>> ReadTableColumnsAsync(DatabaseTarget database, TableName table,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await OpenAsync(database, cancellationToken);
            return (await ReadSchemaAsync(connection, null, database, table, cancellationToken)).Columns;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or ArgumentException or FormatException or TimeoutException)
        {
            throw new DatabaseToolException("the table columns could not be read", ex);
        }
    }
}
