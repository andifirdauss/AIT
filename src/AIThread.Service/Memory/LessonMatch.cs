using System.Text.RegularExpressions;
using AIThread.Common.Memory;

namespace AIThread.Service.Memory;

// A module alone is not evidence that two tasks are alike. Cross-module reuse needs two meaningful
// terms in common; the same component, symbol or explicit test number is sufficient by itself.
internal sealed partial class LessonMatch
{
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "service", "controller", "model", "repository", "test", "tests", "file", "function", "module", "handler",
        "component", "api", "src", "app", "page", "view", "code", "data", "logic", "fix", "new", "check",
        "perbaiki", "kode", "modul", "fungsi", "baru", "cek", "validasi", "validation", "ut"
    };
    private readonly HashSet<string> _tokens;
    private readonly HashSet<string> _modules;
    private readonly HashSet<string> _files;

    [GeneratedRegex(@"\bUT-(\d{4,})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TestNumber();

    public LessonMatch(string text, IReadOnlyCollection<string>? modules = null)
    {
        _tokens = MemoryLabels.Tokens(text, 100).Where(t => !Noise.Contains(t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _modules = new HashSet<string>(modules ?? [], StringComparer.OrdinalIgnoreCase);
        _files = CodeMapHeuristics.References(text).Paths.Select(CodeMapHeuristics.FileStem).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Match number in TestNumber().Matches(text)) _tokens.Add("UT" + number.Groups[1].Value);
    }

    public int Score(string module, IReadOnlyList<string>? keywords)
    {
        if (keywords is not { Count: > 0 }) return 0;
        if (_files.Contains(module) && !Noise.Contains(module)) return 20;
        var same = !module.Equals(ModuleRegistry.CoreModule, StringComparison.OrdinalIgnoreCase)
            && (_modules.Contains(module) || _tokens.Contains(module));
        var matches = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var keyword in keywords)
        {
            if (keyword.StartsWith("UT", StringComparison.OrdinalIgnoreCase) && int.TryParse(keyword.AsSpan(2), out _))
            {
                if (_tokens.Contains(keyword)) return 100;
                continue;
            }
            if (_files.Contains(keyword) && !Noise.Contains(keyword)) return 20;
            var parts = MemoryLabels.KeywordTokens(keyword);
            if (keyword.Length > 4 && _tokens.Contains(keyword) && parts.Count > 1) return 20;
            foreach (var token in parts)
                if (_tokens.Contains(token) && seen.Add(token)) matches++;
        }
        return same && matches > 0 ? 5 + matches : matches >= 2 ? matches : 0;
    }
}
