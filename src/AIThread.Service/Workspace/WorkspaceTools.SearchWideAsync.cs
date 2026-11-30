using System.ComponentModel;
using System.Diagnostics;

namespace AIThread.Service.Workspace;

public sealed partial class WorkspaceTools
{
    internal async Task<string> SearchWideAsync(string query, string? fileGlob, string? path, string? executable, CancellationToken cancellationToken)
    {
        // rg's Unicode folding is not .NET's OrdinalIgnoreCase. Keep non-ASCII and multiline queries in-process.
        if (string.IsNullOrWhiteSpace(query) || query.Length > 1000 || query.Any(c => c < ' ' || c > '~')
            || string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable)
            || !TryResolveBase(path, out var directory, out _))
            return SearchText(query, fileGlob, false, path: path);

        // Pass only paths AIT already allows. Do not give rg the tree to walk, the model's glob, or a shell.
        var files = SearchFiles(directory, fileGlob).ToArray();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            for (var start = 0; start < files.Length;)
            {
                var info = new ProcessStartInfo(executable)
                {
                    WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8
                };
                info.ArgumentList.Insert(0, "--max-filesize");
                info.ArgumentList.Insert(1, MaxSearchFileBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
                foreach (var arg in new[] { "--no-config", "--fixed-strings", "--ignore-case", "--text", "--files-with-matches", "--null", "-e", query, "--" })
                    info.ArgumentList.Add(arg);
                // Leave space under Windows's process command-line limit, including quoted arguments.
                for (var size = 0; start < files.Length && size < 24_000; start++)
                {
                    var file = files[start];
                    info.ArgumentList.Add(file);
                    size += 2 * file.Length + 3;
                }
                using var process = Process.Start(info);
                if (process is null) return SearchCandidates(query, null, 80, files);
                try
                {
                    var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
                    var errors = process.StandardError.ReadToEndAsync(deadline.Token);
                    await process.WaitForExitAsync(deadline.Token);
                    await errors;
                    if (process.ExitCode is not (0 or 1)) return SearchCandidates(query, null, 80, files);
                    candidates.UnionWith((await output).Split('\0', StringSplitOptions.RemoveEmptyEntries));
                }
                finally
                {
                    if (!process.HasExited)
                        try { process.Kill(); }
                        catch (InvalidOperationException) { } // Exited between HasExited and Kill.
                }
            }
            // Re-read candidate lines with AIT's normal matcher, scope order, global limit and secret masking.
            cancellationToken.ThrowIfCancellationRequested();
            return SearchCandidates(query, null, 80, files.Where(candidates.Contains));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is Win32Exception or IOException) { }
        return SearchCandidates(query, null, 80, files);
    }
}
