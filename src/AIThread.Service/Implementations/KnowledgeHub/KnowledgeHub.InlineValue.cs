using System.Text.RegularExpressions;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    [GeneratedRegex("""\b(?<key>[\w.-]{1,128})[ \t]*[=:][ \t]*(?:"[^"\r\n]*"|'[^'\r\n]*'|[^\s]+)""", RegexOptions.CultureInvariant, 500)]
    private static partial Regex InlineValue();
}
