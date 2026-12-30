using System.Text.RegularExpressions;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

internal static partial class RequestText
{
    // Classify the developer turn only. Ambiguous and compound requests keep the normal planner, not a guessed edit.
    internal static bool AnswerOnly(ThreadRequest request)
    {
        if (request.Images is { Count: > 0 } || request.ReplyFiles is not null) return false;
        var text = request.Prompt.Trim();
        return text.Length is > 0 and <= 4000 && Question().IsMatch(text) && !Action().IsMatch(text);
    }

    internal static string? FocusMember(string text)
    {
        if (text.Length > DirectEdit.MaxRequestChars) return null;
        string? name = null;
        foreach (Match match in Member().Matches(text))
        {
            var candidate = match.Groups["name"].Value;
            if (name is not null && name != candidate) return null;
            name = candidate;
        }
        return name;
    }

    internal static bool HighRisk(string text) => BroadChange().IsMatch(text);

    private const RegexOptions PlanningPattern = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    [GeneratedRegex(@"^(?:(?:please|tolong|bisa|could you|can you)\s+)*(?:explain|describe|what (?:is|does|are|do)|how (?:does|do|is|are)|why (?:does|is|are)|where (?:is|are)|jelaskan|terangkan|apa (?:yang|saja|itu|fungsi|arti)|bagaimana (?:cara|alur)|kenapa|mengapa|di mana)\b", PlanningPattern)]
    private static partial Regex Question();

    [GeneratedRegex(@"https?://|\b(?:edit|update|fix|repair|change|replace|add|modify|write|implement|create|generate|apply|move|refactor|rewrite|simplify|delete|remove|rename|install|build|run|execute|tests?|testing|commit|push|deploy|publish|migrate|alter|drop|buat(?:kan)?|ubah(?:kan)?|ganti|perbaiki|benahi|terapkan|implementasikan|tambah(?:kan)?|hapus(?:kan)?|hilangkan|rapikan|pindahkan|tulis(?:kan)?|sederhanakan|sesuaikan|jalankan|eksekusi|pasang|uji|tes|kompilasi|migrasi(?:kan)?)\b", PlanningPattern)]
    private static partial Regex Action();

    [GeneratedRegex(@"\b(?:refactor(?:ing)?|restructure|cross[- ](?:project|module|service)s?|lintas[- ](?:proyek|project|modul|layanan)|rombak|migrasi(?:kan)?|migrat(?:e|ions?)|database|basis data|schema|skema|production|produksi|deploy(?:ment)?|breaking change|public api|kontrak api|hak akses|autentikasi|authentication|authorization|otorisasi)\b", PlanningPattern)]
    private static partial Regex BroadChange();

    [GeneratedRegex(@"(?:\b(?:method|function|fungsi|metode)\s+`?|\b)(?:[\p{L}_][\w]*\.)*(?<name>[\p{L}_]\w*)\s*\(|\b(?:method|function|fungsi|metode)\s+`?(?:[\p{L}_]\w*\.)*(?<name>[\p{L}_]\w*)", PlanningPattern)]
    private static partial Regex Member();
}
