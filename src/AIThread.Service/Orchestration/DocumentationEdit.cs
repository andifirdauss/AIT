using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AIThread.Service.Orchestration;

internal static partial class DocumentationEdit
{
    internal static bool IsRequested(string prompt)
    {
        var intent = RequestText.FirstLine(prompt);
        return RequestText.IsEdit(intent) && Documentation().IsMatch(prompt)
            && (OnlyDocumentation().IsMatch(prompt) || AddDocumentation().IsMatch(intent))
            && !ChangesBehavior().IsMatch(prompt);
    }

    internal static bool IsFollowUp(string prompt) => Repeat().IsMatch(RequestText.FirstLine(prompt))
        && Documentation().IsMatch(prompt) && !ChangesBehavior().IsMatch(prompt);

    internal static bool PreservesCode(string before, string after, CancellationToken token)
    {
        if (before == after) return true;
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var baseline = CSharpSyntaxTree.ParseText(before, options, cancellationToken: token);
        var edited = CSharpSyntaxTree.ParseText(after, options, cancellationToken: token);
        if (!SyntaxFactory.AreEquivalent(baseline, edited, topLevel: false)) return false;
        var a = baseline.GetRoot(token);
        var b = edited.GetRoot(token);
        // Preserve inactive branches, skipped text and compiler directives at their original tokens.
        using var x = a.DescendantTokens().GetEnumerator();
        using var y = b.DescendantTokens().GetEnumerator();
        while (x.MoveNext())
        {
            if (!y.MoveNext() || x.Current.RawKind != y.Current.RawKind || x.Current.Text != y.Current.Text
                || x.Current.IsMissing != y.Current.IsMissing
                || !SameTrivia(x.Current.LeadingTrivia, y.Current.LeadingTrivia)
                || !SameTrivia(x.Current.TrailingTrivia, y.Current.TrailingTrivia)) return false;
        }
        if (y.MoveNext()) return false;
        var known = baseline.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error)
            .CountBy(d => d.Id).ToDictionary();
        foreach (var error in edited.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            var count = known.GetValueOrDefault(error.Id);
            if (count == 0) return false;
            known[error.Id] = count - 1;
        }
        return true;
    }

    private static bool SameTrivia(SyntaxTriviaList left, SyntaxTriviaList right) =>
        left.Where(ProtectedTrivia).Select(t => (t.RawKind, t.ToFullString()))
            .SequenceEqual(right.Where(ProtectedTrivia).Select(t => (t.RawKind, t.ToFullString())));

    private static bool ProtectedTrivia(SyntaxTrivia trivia) => trivia.Kind() is not (
        SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia or SyntaxKind.SingleLineCommentTrivia
        or SyntaxKind.MultiLineCommentTrivia or SyntaxKind.SingleLineDocumentationCommentTrivia
        or SyntaxKind.MultiLineDocumentationCommentTrivia or SyntaxKind.RegionDirectiveTrivia or SyntaxKind.EndRegionDirectiveTrivia);

    [GeneratedRegex(@"\b(?:comments?|komentar|regions?|endregion|dokumentasi|documentation|penjelasan per blok|analogi per blok|informasi per blok|keterangan per blok)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Documentation();

    [GeneratedRegex(@"\b(?:hanya|cuma|only|just)\s+(?:ubah\s+|edit\s+|change\s+|tambahkan?\s+|add\s+)?(?:comments?|komentar|regions?|dokumentasi|documentation|penjelasan)\b|\b(?:comments?|komentar|documentation|dokumentasi)(?:\s+(?:dan|and)\s+(?:#?regions?))?\s+(?:saja|only)\b|\b(?:jangan|tanpa|do not|don't|without)\s+(?:mengubah|ubah|change|changing|modify|modifying)\s+(?:kode|code|logic|logika|behavior|perilaku)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyDocumentation();

    [GeneratedRegex(@"\b(?:add|update|rewrite|simplify|clarify|improve|tambahkan?|sederhanakan|perjelas|rapikan|ubah|ganti)\s+(?:(?:the|all|existing|semua|tiap|setiap)\s+)*(?:comments?|komentar|#?regions?|documentation|dokumentasi)\b|\b(?:put|pasang|beri|kasih|buatkan|tambahkan?)\s+(?:per\s+blok\s+)?(?:#?regions?|komentar|penjelasan)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddDocumentation();

    [GeneratedRegex(@"\b(?:bisa\s+ulangi|tolong\s+ulangi|coba\s+ulangi|repeat\s+(?:it|that|the\s+edit)|redo\s+(?:it|that|the\s+edit))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Repeat();

    [GeneratedRegex(@"\b(?:and|dan|also|serta|sekalian)\s+(?:fix|refactor|rename|implement|delete|remove|disable|enable|perbaiki|hapus|implementasikan|aktifkan|matikan|ubah\s+(?:kode|logika|perilaku))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChangesBehavior();
}
