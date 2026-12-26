using AIThread.Common.Localization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AIThread.Data;

internal static class LocalDbFiles
{
    public static bool IsManaged(SqlConnectionStringBuilder connection) =>
        connection.DataSource.Equals(@"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase)
        && connection.InitialCatalog == "AIThread"
        && connection.IntegratedSecurity
        && string.IsNullOrEmpty(connection.AttachDBFilename);

    public static async Task EnsureReadyAsync(SqlConnectionStringBuilder connection, string directory,
        string legacyDirectory, ILogger logger, CancellationToken cancellationToken)
    {
        var name = connection.InitialCatalog;
        var master = new SqlConnectionStringBuilder(connection.ConnectionString)
        {
            InitialCatalog = "master", Pooling = false, ConnectRetryCount = 0, Enlist = false
        };
        await using var session = new SqlConnection(master.ConnectionString);
        await session.OpenAsync(cancellationToken);
        using var command = session.CreateCommand();

        // Serialize creation and relocation before any application connections are opened.
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                @LockOwner='Session', @LockTimeout=15000;
            SELECT @result;
            """;
        command.Parameters.AddWithValue("@resource", $"AIThread.Create.{name}");
        var result = (int)(await command.ExecuteScalarAsync(cancellationToken))!;
        if (result < 0) throw new InvalidOperationException(Lang.T(
            $"Gagal mengunci penyiapan database lokal AIT ({result}).",
            $"Could not lock setup of the local AIT database ({result})."));

        if (await LocalDbRelocation.PrepareExistingAsync(session, name, directory, legacyDirectory, logger, cancellationToken)) return;

        Directory.CreateDirectory(directory);
        var catalog = Identifier(name);
        var logName = name + "_log";
        command.Parameters.Clear();
        command.CommandText = $"""
            CREATE DATABASE {catalog}
              ON PRIMARY (NAME = {Literal(name)}, FILENAME = {Literal(Path.Combine(directory, name + ".mdf"))})
              LOG ON (NAME = {Literal(logName)}, FILENAME = {Literal(Path.Combine(directory, logName + ".ldf"))});
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);

        // Keep the same isolation default as EF's SQL Server database creation path.
        command.CommandText = $"ALTER DATABASE {catalog} SET READ_COMMITTED_SNAPSHOT ON;";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static string Identifier(string value) => $"[{value.Replace("]", "]]")}]";
    internal static string Literal(string value) => $"N'{value.Replace("'", "''")}'";
}
