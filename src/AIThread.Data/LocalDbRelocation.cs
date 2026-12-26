using AIThread.Common.Localization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AIThread.Data;

// Called under the master-session bootstrap lock, before opening the application database.
internal static class LocalDbRelocation
{
    private const byte Online = 0;
    private const byte Offline = 6;

    public static async Task<bool> PrepareExistingAsync(SqlConnection master, string name, string directory,
        string legacyDirectory, ILogger logger, CancellationToken cancellationToken)
    {
        var journal = Path.Combine(directory, ".relocation");
        var resuming = Directory.Exists(journal);
        var files = await ReadFilesAsync(master, name, cancellationToken);
        if (files.Count == 0 && !resuming) return false;

        var data = new FileMove(name + ".mdf", legacyDirectory, directory);
        var log = new FileMove(name + "_log.ldf", legacyDirectory, directory);
        if (files is not [ { Type: 0 } dataFile, { Type: 1 } logFile ]
            || !data.Matches(dataFile.Path, resuming) || !log.Matches(logFile.Path, resuming))
        {
            if (resuming) throw CannotResume();
            return true; // A custom file layout, or already in the managed directory.
        }

        var state = dataFile.State;
        var atDestination = data.AtDestination(dataFile.Path) && log.AtDestination(logFile.Path);
        if (resuming && state == Online && atDestination)
        {
            Finish(journal, data, log, logger);
            return true;
        }

        if (!resuming && state != Online) return true; // Don't bring someone else's offline database online.

        using var command = master.CreateCommand();
        var database = LocalDbFiles.Identifier(name);
        if (state == Online && !data.AtDestination(dataFile.Path) && !log.AtDestination(logFile.Path))
        {
            if (data.Occupied || log.Occupied)
            {
                logger.LogWarning("Skipping LocalDB relocation: a destination file already exists in {Directory}.", directory);
                return true;
            }
            Directory.CreateDirectory(journal);
            command.CommandText = $"ALTER DATABASE {database} SET OFFLINE WITH NO_WAIT;";
            try { await command.ExecuteNonQueryAsync(cancellationToken); }
            catch (SqlException ex) when (ex.Errors.Cast<SqlError>().Any(error => error.Number is 5061 or 5070))
            {
                logger.LogWarning("Skipping LocalDB relocation while the database is in use. It will be retried next start.");
                return true;
            }
        }
        else if (state != Offline)
        {
            throw CannotResume();
        }

        // Original files stay intact until SQL Server opens the complete pair at the destination. Publish each copy
        // by rename within the destination volume, so a crash cannot leave a partial copy at a final path.
        Copy(data, journal, cancellationToken);
        Copy(log, journal, cancellationToken);
        await SetPathAsync(dataFile, data);
        await SetPathAsync(logFile, log);
        command.CommandText = $"ALTER DATABASE {database} SET ONLINE;";
        await command.ExecuteNonQueryAsync(cancellationToken);
        Finish(journal, data, log, logger);
        return true;

        async Task SetPathAsync(CatalogFile file, FileMove move)
        {
            if (move.AtDestination(file.Path)) return;
            command.CommandText = $"ALTER DATABASE {database} MODIFY FILE (NAME = {LocalDbFiles.Literal(file.Name)}, FILENAME = {LocalDbFiles.Literal(move.Destination)});";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<List<CatalogFile>> ReadFilesAsync(SqlConnection master, string name, CancellationToken cancellationToken)
    {
        using var command = master.CreateCommand();
        command.CommandText = """
            SELECT d.state, f.type, f.name, f.physical_name
            FROM sys.databases d JOIN sys.master_files f ON f.database_id = d.database_id
            WHERE d.name = @name ORDER BY f.type;
            """;
        command.Parameters.AddWithValue("@name", name);
        var files = new List<CatalogFile>(2);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            files.Add(new CatalogFile(reader.GetByte(0), reader.GetByte(1), reader.GetString(2), reader.GetString(3)));
        return files;
    }

    private static void Copy(FileMove move, string journal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (move.Occupied)
        {
            // An interrupted run may have already published this copy. Never trust or overwrite a conflicting file.
            if (!File.Exists(move.Destination) || !SameFileContent(move.Source, move.Destination, cancellationToken))
                throw CannotResume();
            return;
        }

        var staged = move.StagedPath(journal);
        File.Copy(move.Source, staged, overwrite: true);
        using (var file = new FileStream(staged, FileMode.Open, FileAccess.Write)) file.Flush(flushToDisk: true);
        File.Move(staged, move.Destination);
    }

    private static bool SameFileContent(string first, string second, CancellationToken cancellationToken)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        if (a.Length != b.Length) return false;
        var left = new byte[64 * 1024];
        var right = new byte[left.Length];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = a.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
            if (read == 0) return true;
            b.ReadExactly(right.AsSpan(0, read));
            if (!left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read))) return false;
        }
    }

    private static void Finish(string journal, FileMove data, FileMove log, ILogger logger)
    {
        try
        {
            File.Delete(data.Source);
            File.Delete(log.Source);
            File.Delete(data.StagedPath(journal));
            File.Delete(log.StagedPath(journal));
            Directory.Delete(journal);
            logger.LogInformation("Relocated the legacy LocalDB data and log files to {Directory}.", Path.GetDirectoryName(data.Destination));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "LocalDB is online in the new directory. Legacy file cleanup will be retried next start.");
        }
    }

    private static InvalidOperationException CannotResume() => new(Lang.T(
        "Pemindahan LocalDB AIT tidak bisa dilanjutkan karena lokasi atau isi file tidak cocok. Jangan hapus file lama; periksa log dan folder sql.",
        "AIT could not resume the LocalDB move because file paths or contents do not match. Do not delete the old files; check the logs and sql directory."));

    private sealed record CatalogFile(byte State, byte Type, string Name, string Path);

    private sealed record FileMove(string Source, string Destination)
    {
        public FileMove(string fileName, string legacyDirectory, string directory)
            : this(Path.Combine(legacyDirectory, fileName), Path.Combine(directory, fileName)) { }

        public bool Occupied => File.Exists(Destination) || Directory.Exists(Destination);
        public string StagedPath(string journal) => Path.Combine(journal, Path.GetFileName(Destination) + ".part");
        public bool AtDestination(string path) => path.Equals(Destination, StringComparison.OrdinalIgnoreCase);
        public bool Matches(string path, bool resuming) => path.Equals(Source, StringComparison.OrdinalIgnoreCase)
            || resuming && AtDestination(path);
    }
}
