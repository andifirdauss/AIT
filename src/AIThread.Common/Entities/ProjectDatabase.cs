using AIThread.Common.Enums;

namespace AIThread.Common.Entities;

// One local connection that projects can select. It holds an encrypted password, never shared with other machines.
// Provider reuses the memory store providers (SQL Server, PostgreSQL, MySQL, Oracle, SQLite) and their connection builder.
public class ProjectDatabase : BaseEntity
{
    // What the model calls it ("orders-dev"); unique in the catalog.
    public string Name { get; set; } = string.Empty;

    public MemoryStoreProvider Provider { get; set; } = MemoryStoreProvider.SqlServer;
    public string? Host { get; set; }
    public int? Port { get; set; }

    // Database name; the file path for SQLite.
    public string? Database { get; set; }
    public string? Username { get; set; }

    // Encrypted with Data Protection; never sent to a model or returned by the API.
    public string? PasswordProtected { get; set; }

    // Extra connection string keywords ("Encrypt=True;Timeout=30").
    public string? Options { get; set; }

    public DatabaseEnvironment Environment { get; set; } = DatabaseEnvironment.Dev;

    // Rows one query hands the model at most.
    public int MaxRows { get; set; } = 50;

    // change_database may be offered for this database at all.
    public bool AllowWrites { get; set; }

    // Shown to the model: what the database holds.
    public string? Description { get; set; }
}
