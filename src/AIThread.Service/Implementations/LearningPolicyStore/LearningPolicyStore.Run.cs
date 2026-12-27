using System.Text.Json;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.Data.Sqlite;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    private T Run<T>(Guid? projectId, string sql, Func<SqliteCommand, T> execute)
    {
        if (projectId == Guid.Empty)
            throw new AppValidationException(Lang.T("ID proyek tidak valid.", "Invalid project ID."));
        try
        {
            Directory.CreateDirectory(_directory);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = PathName, Pooling = false, DefaultTimeout = 5
            }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "CREATE TABLE IF NOT EXISTS Policies (Project TEXT PRIMARY KEY, Policy TEXT NOT NULL)";
            command.ExecuteNonQuery();
            command.CommandText = sql;
            if (sql.Contains("$project", StringComparison.Ordinal))
                command.Parameters.AddWithValue("$project", projectId?.ToString("N") ?? "");
            return execute(command);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AppValidationException(Lang.T("Tidak dapat mengakses kebijakan pembelajaran lokal. Periksa file policies.db dan izin foldernya.",
                "Cannot access local learning settings. Check policies.db and its folder permissions."));
        }
    }
}
