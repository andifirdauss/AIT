using System.Text.RegularExpressions;

namespace AIThread.Service.Discovery;

// Discovery and local impact analysis need the same contract grammar. Keep URL captures internal to the scanner.
public static class ContractPatterns
{
    private static Regex Pattern(string pattern, bool sensitive = false) => new(pattern,
        RegexOptions.CultureInvariant | (sensitive ? RegexOptions.None : RegexOptions.IgnoreCase), TimeSpan.FromMilliseconds(100));

    public static readonly Regex Model = Pattern(@"\b(?:class|record(?:\s+(?:struct|class))?|interface|type|struct)\s+([A-Z]\w*(?:Dto|DTO|Request|Response|Contract|Event|Command|Message))\b", true);
    public static readonly Regex Mapping = Pattern("""\b(?:app|router|routes|server|endpoints|group)\s*\.\s*(?:Map)?(get|post|put|delete|patch|head|options)\s*\(\s*['"`](/[^'"`\s]{1,180})['"`]""");
    public static readonly Regex Call = Pattern("""\b(?:(fetch|axios)|(?:api|axios|_?http|\w*client)\s*\.\s*(get|post|put|delete|patch|head|options)(?:FromJson|AsJson|String|ByteArray|Stream)?(?:Async)?)\s*(?:<([\w.,<> ]{1,140})>)?\s*\(\s*\$?['"`]([^'"`\s]{1,400})['"`]""");
    private static readonly Regex Verb = Pattern("""\bmethod\s*:\s*['"](get|post|put|patch|delete|head|options)['"]""");
    public static readonly Regex Topic = Pattern("""\b(?:topic|queue|routingKey|exchange|subscribe(?:Async)?|publish(?:Async)?|produce(?:Async)?|queueDeclare(?:Async)?|receiveEndpoint|sendToQueue)\s*(?:\(\s*(?:(?:topic|queue)\s*:\s*)?|[:=]\s*)['"`]([a-z][\w.-]{1,80})['"`]""");

    public static string Method(Match call, string text)
    {
        if (call.Groups[2].Success) return call.Groups[2].Value;
        var start = call.Index + call.Length;
        var options = text.AsSpan(start, Math.Min(250, text.Length - start));
        var end = options.IndexOfAny(')', ';');
        var verb = Verb.Match((end >= 0 ? options[..end] : options).ToString());
        return verb.Success ? verb.Groups[1].Value : "GET";
    }
}
