using System.Collections.Immutable;
using System.Text.Json.Nodes;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

// Tools for the connections selected by a project: reads for the planner, its tools nodes and the tester;
// change_database for the planner only, since it may pause for the developer's permission.
public static partial class PlannerTools
{
    public const string ListDatabases = "list_databases";
    public const string ListDatabaseTables = "list_database_tables";
    public const string ProfileDatabaseColumn = "profile_database_column";
    public const string DescribeTable = "describe_table";
    public const string QueryDatabase = "query_database";
    public const string ChangeDatabase = "change_database";

    // Properties, not fields: static fields of the other part of this class (NameColumn) must not depend on the order in
    // which the parts are initialized.
    public static ImmutableArray<string> Databases => [.. DatabaseReads, ChangeDatabase];

    // The reads, offered to the tester too.
    public static ImmutableArray<string> DatabaseReads => [ListDatabases, ListDatabaseTables, DescribeTable, ProfileDatabaseColumn, QueryDatabase];

    public static IEnumerable<JsonObject> DatabaseDefinitions(bool canChange)
    {
        yield return ListDatabasesDefinition();
        yield return ListDatabaseTablesDefinition();
        yield return DescribeTableDefinition();
        yield return ProfileDatabaseColumnDefinition();
        yield return QueryDatabaseDefinition();
        if (canChange) yield return ChangeDatabaseDefinition();
    }

    public static JsonObject ListDatabasesDefinition() =>
        ChatMessages.Function(ListDatabases,
            "List the databases the project selected: alias, engine, environment and access. Use list_database_tables to discover schema without querying catalog data.",
            Schema("""{ "type": "object", "properties": {} }"""));

    internal static JsonObject ListDatabaseTablesDefinition() =>
        ChatMessages.Function(ListDatabaseTables, "List up to 200 tables and views visible to the selected connection (schema metadata, no row values).",
            Schema("""{ "type": "object", "properties": { "database": { "type": "string", "description": "Alias from list_databases." } }, "required": ["database"] }"""));

    internal static JsonObject ProfileDatabaseColumnDefinition() =>
        ChatMessages.Function(ProfileDatabaseColumn,
            "Show up to 20 most frequent values of a column as tokens and their derived counts. Groups below five rows are omitted. Use exact schema/table and column names from list_database_tables and describe_table.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "database": { "type": "string", "description": "Alias from list_databases." },
                "table": { "type": "string", "description": "Qualified SQL table name from list_database_tables." },
                "column": { "type": "string", "description": "Exact column name from describe_table, without SQL quotes." }
              },
              "required": ["database", "table", "column"]
            }
            """));

    public static JsonObject DescribeTableDefinition() =>
        ChatMessages.Function(DescribeTable,
            "Columns of one table (type, nullable, primary key, identity, computed) and its row count. Use it before writing SQL against a table you have not seen.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "database": { "type": "string", "description": "Name from list_databases." },
                "table": { "type": "string", "description": "Table name, with its schema when it is not the default one, e.g. \"dbo.Orders\" or \"public.orders\". Quote a name with mixed case the way the engine needs it." }
              },
              "required": ["database", "table"]
            }
            """));

    public static JsonObject QueryDatabaseDefinition() =>
        ChatMessages.Function(QueryDatabase,
            "Run one read-only SELECT or WITH … SELECT on a project database. Every non-NULL cell, including SQL expressions and aggregates, returns an opaque token. Columns are numbered in SELECT order. Compare tokens for equality; use ORDER BY for rank and profile_database_column for derived frequencies. Never guess original values or put tokens into SQL as literals.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "database": { "type": "string", "description": "Name from list_databases." },
                "sql": { "type": "string", "description": "One SELECT statement in the database's own dialect (e.g. TOP for SQL Server, LIMIT for PostgreSQL/MySQL/SQLite, FETCH FIRST for Oracle)." },
                "max_rows": { "type": "integer", "description": "Rows to return, capped at the connection's configured limit." }
              },
              "required": ["database", "sql"]
            }
            """));

    public static JsonObject ChangeDatabaseDefinition() =>
        ChatMessages.Function(ChangeDatabase,
            "Change rows of a writable project database with one INSERT, UPDATE, DELETE or MERGE on one table with a primary key. AIT backs up, dry-tests the change and restore, and requires permission before committing. For Prod also provide sqlite_sql for a local rehearsal. Do not use opaque tokens from query_database as SQL literals. Change only what the user requests.",
            Schema("""
            {
              "type": "object",
              "properties": {
                "database": { "type": "string", "description": "Name from list_databases." },
                "sql": { "type": "string", "description": "One INSERT/UPDATE/DELETE/MERGE in the database's own dialect, with a WHERE that selects exactly the intended rows." },
                "sqlite_sql": { "type": "string", "description": "The same change written for SQLite (no schema prefix, SQLite functions), for the local rehearsal of a Prod database. Required for Prod." },
                "reason": { "type": "string", "description": "One sentence, in the developer's language: what the change fixes (shown when the developer is asked to allow it)." }
              },
              "required": ["database", "sql", "reason"]
            }
            """));
}
