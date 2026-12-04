using System.Text.RegularExpressions;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    // Match instructions, not words in app names, paths, or phrases such as "without committing".
    [GeneratedRegex("""
        (?: ^ | \n | [.;,]\s+ | \b(?:then|and|lalu|kemudian|terus|dan)\s+ )
        \s*(?:(?:please|tolong|mohon|silakan|bisa|can\s+you|could\s+you)\s+)?(?:sekalian\s+)?`?
        (?:
            git\s+(?:commit|push)\b
          | (?:commit|push)(?=$|[\s`.,;!?])(?!\s+(?:messages?|history|status|logs?|notifications?)\b)
          | (?:create|make|buat(?:kan)?)\s+(?:(?:a|the|new)\s+)*(?:git\s+)?branch\b
          | (?:open|create|buat(?:kan)?|buka(?:kan)?)\s+(?:(?:a|the|new)\s+)*(?:(?:pull|merge)\s+request|PR|MR)\b
        )
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex PublishRequestPattern();
}
