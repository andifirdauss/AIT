using System.Text.RegularExpressions;

namespace AIThread.Service.Orchestration;

internal static partial class RequestText
{
    internal static string FirstLine(string text)
    {
        var lines = text.AsSpan().TrimStart().EnumerateLines();
        return lines.MoveNext() ? lines.Current.ToString() : string.Empty;
    }

    internal static bool IsEdit(string text) => Edit().IsMatch(text);

    [GeneratedRegex(@"^(?:(?:please|tolong|coba|langsung|bisa|dapatkah|can you|could you|kamu)\s+)*(?:edit|update|fix|change|add|rewrite|simplify|clarify|improve|apply|perbaiki|benahi|ubah|ganti|tambahkan?|rapikan|sederhanakan|perjelas|beri|kasih|terapkan)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Edit();
}
