using System.Text.RegularExpressions;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    // A finding is single-line prose, not a source excerpt, method call, credential or machine path.
    [GeneratedRegex(@"[\p{C}\p{Zl}\p{Zp}\\`{};=<>]|(?:^|[^\w])/|\w\(|\b(?:bearer\s+|(?:password|token|secret|api[_-]?key|credential|pwd)\s*:)|^\s*(?:public|private|protected|internal|class|interface|def|function|return|import|namespace|using|select|insert|update|delete)\s+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex UnsafeText();
}
