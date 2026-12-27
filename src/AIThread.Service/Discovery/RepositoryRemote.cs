using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using AIThread.Common.Localization;
using AIThread.Service.Security;

namespace AIThread.Service.Discovery;

public static partial class RepositoryRemote
{
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048 || input.Any(char.IsControl)) return null;
        var value = input.Trim();
        if (value.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
        {
            var colon = value.IndexOf(':');
            if (colon <= 4 || value.AsSpan(4, colon - 4).ContainsAny('/', '@')) return null;
            value = $"ssh://{value[..colon]}/{value[(colon + 1)..]}";
        }
        if (value.Contains('\\') || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "ssh") || uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback ||
            uri.Host.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')) ||
            uri.Scheme == "ssh" && (uri.UserInfo != "git" || uri.Port is not (-1 or 22))) return null;

        // Validate the original path before Uri can collapse dot segments. Do not retain userinfo, query or fragment.
        var raw = value.Split(['?', '#'], 2)[0];
        var slash = raw.IndexOf('/', uri.Scheme.Length + 3);
        if (slash < 0) return null;
        var path = raw[(slash + 1)..].TrimEnd('/');
        if (path.Split('/').Any(p => p is "" or "." or ".." || p.Length > 128 ||
            p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))) return null;
        var host = uri.Host;
        if (host == "ssh.dev.azure.com" && path.Split('/') is ["v3", var org, var project, var repo])
        {
            host = "dev.azure.com";
            path = $"{org}/{project}/_git/{repo}";
        }
        var port = uri.Scheme == "https" && !uri.IsDefaultPort ? $":{uri.Port}" : "";
        var result = $"https://{host}{port}/{path}";
        return TokenPrefix().IsMatch(result) || SecretRules.Redact(result, false, null, static (_, _) => "") != result ? null : result;
    }

    [GeneratedRegex(@"\b(?:gh[pousr]_|github_pat_|glpat-|glrt-|gldt-|xox[baprs]-|sk-)[a-z0-9_-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TokenPrefix();

    // Read just this repository's own bounded config. Never follow gitdir files, includes or symlinks.
    public static string? Local(string root)
    {
        try
        {
            var git = RepositoryFolders.Validate(Path.Combine(RepositoryFolders.Validate(root), ".git"));
            var config = new FileInfo(Path.Combine(git, "config"));
            const int limit = 128 * 1024;
            if (!config.Exists || (config.Attributes & FileAttributes.ReparsePoint) != 0 || config.Length is 0 or > limit) return null;
            using var reader = config.OpenText();
            var origin = false;
            var remaining = limit;
            while (remaining > 0 && reader.ReadLine() is { } raw)
            {
                remaining -= raw.Length + 1;
                var line = raw.Trim();
                if (line.StartsWith('[')) origin = OriginSection().IsMatch(line);
                else if (origin)
                {
                    var i = line.IndexOf('=');
                    if (i > 0 && line[..i].Trim().Equals("url", StringComparison.OrdinalIgnoreCase))
                        return Normalize(line[(i + 1)..].Trim().Trim('"'));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return null;
    }

    [GeneratedRegex(@"^\[\s*remote\s+""origin""\s*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OriginSection();

    public static async Task<string> CloneAsync(string remote, string destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var url = Normalize(remote) ?? throw new InvalidOperationException(Lang.T(
            "Gunakan URL HTTPS repositori Git tanpa kredensial.", "Use an HTTPS Git repository URL without credentials."));
        try
        {
            if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathFullyQualified(destination))
                throw new InvalidOperationException(Lang.T("Pilih lokasi tujuan lengkap.", "Choose an absolute destination path."));
            var target = Path.TrimEndingDirectorySeparator(destination);
            var parent = RepositoryFolders.Validate(Path.GetDirectoryName(target) ?? "");
            var name = Path.GetFileName(target);
            if (name is "" or "." or ".." || name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Lang.T("Pilih nama folder baru.", "Choose a new folder name."));
            var full = RepositoryFolders.FullPath(Path.Combine(parent, name));
            if (Path.Exists(full) || new DirectoryInfo(full).LinkTarget != null)
                throw new InvalidOperationException(Lang.T("Folder tujuan sudah ada. Pilih nama baru.", "Destination already exists. Choose a new name."));

            // Publish by rename only after a successful checkout. Never clean up a user-supplied path.
            var scratch = Directory.CreateDirectory(Path.Combine(parent, $".ait-clone-{Guid.NewGuid():N}"));
            try
            {
                await CloneAnonymousAsync(url, scratch.FullName, ct);
                ct.ThrowIfCancellationRequested();
                Directory.Move(Path.Combine(scratch.FullName, "repo"), full);
                return full;
            }
            finally
            {
                try { scratch.Delete(recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException(Lang.T("Periksa folder tujuan, izin tulis, dan ruang disk.",
                "Check the destination folder, write permissions and disk space."));
        }
    }

    private static async Task CloneAnonymousAsync(string url, string scratch, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = scratch, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-c", "core.hooksPath=/dev/null", "-c", "core.symlinks=false", "-c", "credential.helper=",
                "-c", "http.followRedirects=false", "clone", "--quiet", "--template=", "--no-recurse-submodules", "--", url, "repo" }
        };
        // No inherited URL rewrites, injected config, credential helpers, askpass or .netrc.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment.Remove("SSH_ASKPASS");
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(scratch, "empty.config");
        start.Environment["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(scratch);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "https";
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = scratch;
        start.Environment["LC_ALL"] = "C";
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception)
        {
            throw new InvalidOperationException(Lang.T("Git tidak dapat dijalankan. Periksa instalasi Git dan PATH.",
                "Git could not start. Check your Git installation and PATH."));
        }
        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var error = ReadErrorAsync(process.StandardError, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await output;
            var message = await error;
            if (process.ExitCode == 0) return;
            // Never return Git stderr: even an anonymous server can send sensitive text.
            if (message.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("could not create work tree", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Lang.T("Periksa izin tulis folder tujuan.", "Check destination write permissions."));
            if (message.Contains("authentication", StringComparison.OrdinalIgnoreCase) || message.Contains("username", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("not found", StringComparison.OrdinalIgnoreCase) || message.Contains("403") || message.Contains("401"))
                throw new InvalidOperationException(Lang.T(
                    "Repositori tidak ditemukan atau akses anonim ditolak. Untuk repo privat, clone dengan alat perusahaan lalu pilih folder lokal.",
                    "Repository not found or anonymous access denied. For private repositories, clone using company tools and select the local folder."));
            throw NetworkFailure();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            ct.ThrowIfCancellationRequested();
            throw NetworkFailure();
        }
    }

    private static async Task<string> ReadErrorAsync(StreamReader reader, CancellationToken ct)
    {
        var buffer = new char[4096];
        var count = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
        if (count == buffer.Length) await reader.BaseStream.CopyToAsync(Stream.Null, ct);
        return new string(buffer, 0, count);
    }

    private static InvalidOperationException NetworkFailure() => new(Lang.T(
        "Clone HTTPS anonim gagal atau waktu habis. Periksa jaringan, VPN, URL Git, dan akses repositori.",
        "Anonymous HTTPS clone failed or timed out. Check the network, VPN, Git URL and repository access."));
}
