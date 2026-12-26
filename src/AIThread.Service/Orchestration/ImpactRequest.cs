using System.Text.RegularExpressions;

namespace AIThread.Service.Orchestration;

// Err on the side of reporting: a hypothetical edit in a question is not permission to implement it.
internal static partial class ImpactRequest
{
    public static bool Only(string prompt) => ImpactAnalysis.Requested(prompt)
        && (ReadOnly().IsMatch(prompt) || !Implementation().IsMatch(prompt));

    [GeneratedRegex(@"\b(?:tanpa (?:edit|mengubah|perubahan)|jangan (?:ubah|edit|implementasikan)|(?:analisis|analisa) saja|analysis only|do not (?:edit|change|implement)|without (?:edits|changes|editing|changing)|read.only|(?:apa|bagaimana) dampak(?:nya)? (?:jika|kalau)|what (?:is|would be) the impact (?:of|if))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadOnly();

    [GeneratedRegex(@"(?:^\s*(?:tolong |please )?|\b(?:lalu|kemudian|dan|then|and|setelah itu)\s+)(?:implementasikan|terapkan|ubah|perbaiki|tambahkan|hapus|kerjakan|implement|apply|change|fix|add|remove|update|edit)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Implementation();
}
