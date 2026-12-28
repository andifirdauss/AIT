using AIThread.Service.Interfaces;
using AIThread.Service.Security;

namespace AIThread.Service.Discovery;

// Neither developer notes nor memory prose are sent verbatim. Keep only integration vocabulary and
// references to identities already in this assessment, in order (including negation).
internal static class DiscoveryClues
{
    private static readonly HashSet<string> Vocabulary = new(StringComparer.OrdinalIgnoreCase)
    {
        "not", "no", "never", "instead", "only", "old", "new", "legacy", "deprecated", "replaced", "by", "from", "to",
        "bukan", "tidak", "jangan", "hanya", "lama", "baru", "diganti", "pengganti", "oleh", "dari", "ke", "atau",
        "internal", "external", "eksternal", "local", "lokal", "public", "publik", "vendor", "third", "party", "pihak", "ketiga",
        "service", "layanan", "client", "server", "calls", "memanggil", "uses", "memakai", "menggunakan", "implements",
        "api", "endpoint", "route", "rute", "http", "grpc", "dto", "gateway", "proxy", "redirect", "callback", "config",
        "configuration", "konfigurasi", "test", "production", "staging", "dev", "vpn", "offline", "unavailable", "missing"
    };

    internal static string? Label(string name, ISecretGuard secrets)
    {
        if (name.Length is < 2 or > 90 || !char.IsAsciiLetter(name[0]) || name.Contains("..") ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-')) || name.Count(char.IsAsciiDigit) > 6 ||
            SecretRules.IsSecretKey(name) || name.Contains("bearer", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("password", StringComparison.OrdinalIgnoreCase) || name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("token", StringComparison.OrdinalIgnoreCase) || name.Contains("credential", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("ghp_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) ||
            SecretRules.Redact(name, true, null, static (_, _) => "") != name || secrets.Redact(name) != name) return null;
        return name;
    }

    internal static string[] Extract(string? text, IReadOnlyDictionary<string, string> names, ISecretGuard secrets)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var masked = secrets.Redact(SecretRules.Redact(text[..Math.Min(text.Length, 4096)], true, null, static (_, _) => ""));
        var clues = new List<string>();
        foreach (var raw in masked.Split([' ', '\r', '\n', '\t', ',', '(', ')', ';', ':'], StringSplitOptions.RemoveEmptyEntries))
        {
            var word = raw.Trim('.', '"', '\'', '`');
            if (names.TryGetValue(word, out var alias)) clues.Add(alias);
            else if (Vocabulary.Contains(word)) clues.Add(word.ToLowerInvariant());
            if (clues.Count == 32) break;
        }
        return clues.ToArray();
    }
}
