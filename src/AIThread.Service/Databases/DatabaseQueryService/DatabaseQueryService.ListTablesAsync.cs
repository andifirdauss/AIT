using System.Data.Common;
using AIThread.Common.Enums;

namespace AIThread.Service.Databases;

public sealed partial class DatabaseQueryService
{
    public async Task<IReadOnlyList<TableName>> ListTablesAsync(DatabaseTarget database, CancellationToken cancellationToken = default)
    {
        var sql = database.Provider switch
        {
            MemoryStoreProvider.SqlServer => "SELECT TOP (201) TABLE_SCHEMA, TABLE_NAME FROM INFORMATION_SCHEMA.TABLES ORDER BY TABLE_SCHEMA, TABLE_NAME",
            MemoryStoreProvider.PostgreSql => "SELECT table_schema, table_name FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY table_schema, table_name LIMIT 201",
            MemoryStoreProvider.MySql => "SELECT TABLE_SCHEMA, TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_SCHEMA, TABLE_NAME LIMIT 201",
            MemoryStoreProvider.Oracle => "SELECT OWNER, OBJECT_NAME FROM ALL_OBJECTS WHERE OBJECT_TYPE IN ('TABLE', 'VIEW') AND OWNER = SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') ORDER BY OWNER, OBJECT_NAME FETCH FIRST 201 ROWS ONLY",
            MemoryStoreProvider.Sqlite => "SELECT NULL, name FROM main.sqlite_schema WHERE type IN ('table', 'view') AND name NOT GLOB 'sqlite_*' ORDER BY name LIMIT 201",
            _ => throw new DatabaseToolException("the database engine is not supported")
        };
        try
        {
            await using var connection = await OpenAsync(database, cancellationToken);
            await using var command = Command(connection, null, sql);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var tables = new List<TableName>();
            while (await reader.ReadAsync(cancellationToken))
                tables.Add(new TableName(reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetString(1)));
            return tables;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or ArgumentException or FormatException or TimeoutException)
        {
            throw new DatabaseToolException("the tables could not be listed", ex);
        }
    }
}
