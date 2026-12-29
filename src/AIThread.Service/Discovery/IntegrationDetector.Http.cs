using AIThread.Common.DTOs;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private readonly List<(string File, string Text)> httpSources = [];
        private readonly Dictionary<string, List<(string Folder, string? Value)>> httpSettings = new(IgnoreCase);
        private readonly HashSet<IntegrationSite> unresolvedHttp = [];
        private int httpSettingCount;

        private void RememberHttpSetting(string file, string key, string? value)
        {
            key = key.Replace("__", ":", StringComparison.Ordinal);
            if (key.Length is 0 or > 160 || Sensitive.IsMatch(key)) return;
            var slash = file.LastIndexOf('/');
            var folder = slash < 0 ? "" : file[..(slash + 1)];
            if (httpSettingCount >= 8192) { Partial = true; return; }
            if (value is { Length: > 400 }) value = null;
            if (!httpSettings.TryGetValue(key, out var entries)) httpSettings.Add(key, entries = []);
            if (entries.Contains((folder, value))) return;
            entries.Add((folder, value));
            httpSettingCount++;
        }

        private string? HttpSetting(string sourceFile, string key)
        {
            if (!httpSettings.TryGetValue(key.Replace("__", ":", StringComparison.Ordinal), out var entries)) return null;
            var depth = -1;
            string? value = null;
            var conflict = false;
            foreach (var (folder, found) in entries)
            {
                if (folder.Length < depth || !sourceFile.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
                if (folder.Length > depth) { depth = folder.Length; value = found; conflict = false; }
                else if (!string.Equals(value, found, StringComparison.Ordinal)) conflict = true;
            }
            return conflict ? null : value;
        }

        private void RecordHttp(string file, int line, string? method, string? target, string? origin = null)
        {
            var verb = method != null && VerbOnly.IsMatch(method) ? method.ToUpperInvariant() : null;
            var source = origin?.Replace(':', '.');
            if (source != null && !Valid(source)) source = null;
            void Unresolved()
            {
                if (unresolvedHttp.Count >= 256) { Partial = true; return; }
                Site(unresolvedHttp, 256, file, line, "unresolved-http", source == null ? verb : verb == null ? source : $"{verb} · {source}");
            }
            if (target is null || verb is null) { Unresolved(); return; }
            if (target.Length > 600 || target.Contains('\\') || target.Any(char.IsControl) ||
                !Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                uri.UserInfo.Length != 0 || uri.Host.Length == 0 || uri.IsLoopback ||
                uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) || uri.Host is "0.0.0.0" or "[::]") return;
            var authority = target.IndexOf("://", StringComparison.Ordinal);
            if (authority < 0) return;
            var separator = target.IndexOfAny(['/', '?', '#'], authority + 3);
            var end = separator < 0 ? target.Length : separator;
            if (target.AsSpan(authority + 3, end - authority - 3).IndexOfAny("{}$@") >= 0) return;
            var path = separator >= 0 && target[separator] == '/' ? target[separator..] : "/";
            var labels = uri.IdnHost.TrimEnd('.').Split('.');
            var zone = labels[^1].ToLowerInvariant();
            var dns = uri.HostNameType == UriHostNameType.Dns;
            var internet = dns && labels.Length > 1 && zone is not ("internal" or "local" or "lan" or "corp" or "home" or "intranet" or "private" or "invalid" or "test") && zone.Length >= 2 && zone.All(char.IsAsciiLetter);
            // Do not export raw authorities from public URLs or IP addresses. Use a route label instead.
            var name = dns && !internet && Valid(labels[0]) && !Generic.IsMatch(labels[0]) &&
                Key(labels[0]).Length >= 2 && !Generic.IsMatch(Key(labels[0])) ? labels[0] : null;
            if (!Route(verb, path, file, line, "call", name, internet ? "external" : null)) Unresolved();
        }
    }
}
