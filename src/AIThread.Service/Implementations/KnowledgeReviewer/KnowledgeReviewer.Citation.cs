using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeReviewer
{
    private static string? Citation(KnowledgeReviewItem item)
    {
        if (item.Line < 1) return null;
        var prefix = $"{item.Line}: ";
        string? citation = null;
        foreach (var line in item.Evidence.AsSpan().EnumerateLines())
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (citation is not null || line[prefix.Length..].IsWhiteSpace()) return null;
            citation = line.ToString();
        }
        return citation;
    }
}
