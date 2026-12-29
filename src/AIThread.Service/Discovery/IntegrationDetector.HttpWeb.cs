using System.Text;
using System.Text.RegularExpressions;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private static readonly Regex VueTag = Pattern("""<!--[\s\S]*?(?:-->|\z)|</?(?<name>[a-z][\w:-]*)(?:"[^"]*"|'[^']*'|[^'"<>])*>""");
        private static readonly Regex VueRawEnd = Pattern("""</(?:script|style)\s*>""");
        private static readonly Regex VueScriptAttribute = Pattern("""\s+(?<key>[^\s=/>]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+)))?""");

        private void ScanWebHttp(string file, string text)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is not (".js" or ".ts" or ".jsx" or ".tsx" or ".mjs" or ".cjs" or ".mts" or ".cts" or ".vue")) return;
            if (!text.AsSpan().Contains('(')) return;
            var position = 0;
            var line = 1;
            void Record(int offset, string? method, WebValue target)
            {
                while (position < offset)
                {
                    var c = text[position++];
                    if (c == '\n' || c == '\r' && (position == text.Length || text[position] != '\n')) line++;
                }
                RecordHttp(file, line, method, target.Text, target.Origin);
            }

            var web = new WebSource(text, key => HttpSetting(file, key), Record, ct);
            if (extension != ".vue")
            {
                web.Read(0, text.Length);
                return;
            }

            // A Vue SFC can have two script blocks; markup, comments, and raw style are not JS evidence.
            var tags = new List<string>();
            for (var start = 0; start < text.Length;)
            {
                ct.ThrowIfCancellationRequested();
                var tag = VueTag.Match(text, start);
                if (!tag.Success) break;
                start = tag.Index + tag.Length;
                var name = tag.Groups["name"].Value.ToLowerInvariant();
                if (name.Length == 0) continue;
                if (text[tag.Index + 1] == '/')
                {
                    var parent = tags.LastIndexOf(name);
                    if (parent >= 0) tags.RemoveRange(parent, tags.Count - parent);
                }
                else if (text[start - 2] != '/' && name is "script" or "style")
                {
                    var end = VueRawEnd.Match(text, start);
                    while (end.Success && !text.AsSpan(end.Index + 2, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase))
                        end = end.NextMatch();
                    if (tags.Count == 0 && name == "script" && ScriptLanguage(tag.Value))
                        web.Read(start, end.Success ? end.Index : text.Length);
                    if (!end.Success) break;
                    start = end.Index + end.Length;
                }
                else if (text[start - 2] != '/' && name is not ("area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input" or "link" or "meta" or "param" or "source" or "track" or "wbr"))
                {
                    if (tags.Count == 64) { Partial = true; return; }
                    tags.Add(name);
                }
            }
        }

        private static bool ScriptLanguage(string tag)
        {
            foreach (Match attr in VueScriptAttribute.Matches(tag))
            {
                var key = attr.Groups["key"].Value.ToLowerInvariant();
                if (key == "src") return false;
                if (key is not ("lang" or "type")) continue;
                var value = (attr.Groups[1].Value + attr.Groups[2].Value + attr.Groups[3].Value).ToLowerInvariant();
                if (value is not ("js" or "jsx" or "ts" or "tsx" or "module" or "text/javascript" or "application/javascript" or "text/typescript")) return false;
            }
            return true;
        }

        private readonly record struct WebValue(string? Text, string? Origin = null);

        private sealed class WebSource(string text, Func<string, string?> setting, Action<int, string?, WebValue> record, CancellationToken cancel)
        {
            private const int DepthLimit = 12;
            private const int ValueLimit = 2048;
            private enum Kind { Symbol, Name, String, Template, Opaque }
            private readonly record struct Token(Kind Kind, int Start, int End, int Match = -1);
            private readonly record struct Expr(int Start, int End)
            {
                public bool Empty => Start == End;
            }
            private enum BindingKind { Unknown, Constant, Axios }
            private readonly record struct Binding(BindingKind Kind, Expr Initializer, int Position);
            private readonly record struct Option(bool Present, WebValue Value);
            private readonly record struct Options(Option Url, Option Method, Option Base, Option Absolute)
            {
                public static Options Unknown { get; } = new(new(true, default), new(true, default), new(true, default), new(true, default));
            }
            private readonly record struct Client(Option Base, Option Absolute);
            private readonly record struct DefaultWrite(int Token, bool Traceable, Expr Value);

            private List<Token> tokens = [];
            private int[] scopes = [];
            private readonly Dictionary<(int Scope, string Name), Binding> bindings = [];
            private readonly Dictionary<(int Scope, string Name), int> mutatedOptions = [];
            private readonly Dictionary<(int Scope, string Name, string Property), DefaultWrite> defaults = [];

            public void Read(int start, int end)
            {
                tokens = Tokenize(start, end);
                if (tokens.Count == 0) return;
                scopes = new int[tokens.Count];
                bindings.Clear();
                mutatedOptions.Clear();
                defaults.Clear();
                var enclosing = new Stack<(int Scope, int End)>();
                for (var i = 0; i < tokens.Count; i++)
                {
                    if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    while (enclosing.TryPeek(out var done) && done.End <= i) enclosing.Pop();
                    scopes[i] = enclosing.TryPeek(out var parent) ? parent.Scope : -1;
                    if (Is(i, "{") && Match(i) > i) enclosing.Push((i, Match(i)));
                    else if (Is(i, "=>") && !Is(i + 1, "{"))
                    {
                        var endOfBody = StatementEnd(i + 1);
                        if (endOfBody > i + 1) enclosing.Push((i, endOfBody));
                    }
                }
                for (var i = 0; i < tokens.Count; i++)
                {
                    if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    ReadBinding(i);
                }
                for (var i = 0; i < tokens.Count; i++)
                {
                    if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    ReadWrites(i);
                }
                for (var i = 0; i < tokens.Count; i++)
                {
                    if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    ReadSend(i);
                }
            }

            private List<Token> Tokenize(int start, int end)
            {
                var result = new List<Token>();
                var open = new Stack<int>();
                for (var i = start; i < end;)
                {
                    var c = text[i];
                    if (char.IsWhiteSpace(c)) { i++; continue; }
                    var tail = text.AsSpan(i, end - i);
                    if (i == start && tail.StartsWith("#!", StringComparison.Ordinal) || c == '<' && tail.StartsWith("<!--", StringComparison.Ordinal))
                    {
                        var newline = tail.IndexOfAny('\r', '\n');
                        i = newline < 0 ? end : i + newline;
                        continue;
                    }
                    var previous = result.Count - 1;
                    var expression = previous < 0 || AllowsExpression(result, previous);
                    if (c == '/' && i + 1 < end && text[i + 1] is '/' or '*') { i = SkipComment(i, end); continue; }
                    var from = i++;
                    var kind = Kind.Symbol;
                    if (IsNameStart(c))
                    {
                        while (i < end && IsNamePart(text[i])) i++;
                        kind = Kind.Name;
                    }
                    else if (c is '\'' or '"') { i = SkipQuoted(from, end); kind = Kind.String; }
                    else if (c == '`') { i = SkipTemplate(from, end, 0); kind = Kind.Template; }
                    else if (c == '/' && expression) { i = SkipRegex(from, end); kind = Kind.Opaque; }
                    else if (c == '<' && expression && i < end && (IsNameStart(text[i]) || text[i] == '>') &&
                             TrySkipJsx(from, end, out var afterJsx)) { i = afterJsx; kind = Kind.Opaque; }
                    else if (i < end && ((c == '=' && text[i] is '=' or '>') || (c == '?' && text[i] is '.' or '?') ||
                                            (c is '+' or '-' or '&' or '|' && text[i] == c))) i++;
                    else if (c == '.' && i + 1 < end && text[i] == '.' && text[i + 1] == '.') i += 2;
                    else if (char.IsAsciiDigit(c))
                    {
                        while (i < end && (IsNamePart(text[i]) || text[i] == '.')) i++;
                        kind = Kind.Opaque;
                    }
                    var index = result.Count;
                    if ((index & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    if (kind == Kind.Symbol && i == from + 1)
                    {
                        if (c is '(' or '[' or '{') open.Push(index);
                        else if (c is ')' or ']' or '}' && open.TryPeek(out var first) &&
                                 text[result[first].Start] == (c == ')' ? '(' : c == ']' ? '[' : '{'))
                        {
                            open.Pop();
                            result[first] = result[first] with { Match = index };
                            result.Add(new(kind, from, i, first));
                            continue;
                        }
                    }
                    result.Add(new(kind, from, i));
                }
                return result;
            }

            private bool AllowsExpression(List<Token> source, int index)
            {
                var span = Text(source[index]);
                if (span is "(" or "[" or "{" or "=" or "=>" or "," or ":" or ";" or "?" or "!" or "return" or "throw" or "yield" or "await" or "case" or "else" or "&&" or "||" or "??") return true;
                var open = source[index].Match;
                if (open < 0) return false;
                if (span is ")" && open > 0) return Text(source[open - 1]) is "if" or "for" or "while" or "with";
                return span is "}" && (open == 0 || Text(source[open - 1]) is ")" or "else" or ";" or "try" or "finally" or "{");
            }

            private int SkipQuoted(int start, int end)
            {
                for (var i = start + 1; i < end; i++)
                {
                    if (text[i] == text[start]) return i + 1;
                    if (text[i] is '\n' or '\r') return i;
                    if (text[i] != '\\') continue;
                    if (++i < end && text[i] == '\r' && i + 1 < end && text[i + 1] == '\n') i++;
                }
                return end;
            }

            private int SkipComment(int start, int end)
            {
                var span = text.AsSpan(start + 2, end - start - 2);
                var offset = text[start + 1] == '/' ? span.IndexOfAny('\r', '\n') : span.IndexOf("*/", StringComparison.Ordinal);
                return offset < 0 ? end : start + 2 + offset + (text[start + 1] == '/' ? 0 : 2);
            }

            private int SkipRegex(int start, int end)
            {
                var characterClass = false;
                for (var i = start + 1; i < end; i++)
                {
                    if (text[i] is '\r' or '\n') return i;
                    if (text[i] == '\\') { i++; continue; }
                    if (text[i] == '[') characterClass = true;
                    if (text[i] == ']') characterClass = false;
                    if (text[i] != '/' || characterClass) continue;
                    while (++i < end && IsNamePart(text[i])) { }
                    return i;
                }
                return end;
            }

            private int SkipTemplate(int start, int end, int depth)
            {
                if (depth >= DepthLimit) return end;
                for (var i = start + 1; i < end; i++)
                {
                    if (text[i] == '`') return i + 1;
                    if (text[i] == '\\') { i++; continue; }
                    if (text[i] == '$' && i + 1 < end && text[i + 1] == '{') i = SkipHole(i + 1, end, depth + 1) - 1;
                }
                return end;
            }

            private int SkipHole(int start, int end, int depth)
            {
                var braces = 1;
                var expression = true;
                for (var i = start + 1; i < end; i++)
                {
                    var c = text[i];
                    if (char.IsWhiteSpace(c)) continue;
                    if (c == '/' && i + 1 < end && text[i + 1] is '/' or '*') { i = SkipComment(i, end) - 1; continue; }
                    if (c is '\'' or '"') i = SkipQuoted(i, end) - 1;
                    else if (c == '`') i = SkipTemplate(i, end, depth) - 1;
                    else if (c == '/' && expression) i = SkipRegex(i, end) - 1;
                    else if (c == '{') braces++;
                    else if (c == '}' && --braces == 0) return i + 1;
                    expression = c is '(' or '[' or '{' or ':' or ',' or '?' or '=';
                }
                return end;
            }

            private bool TrySkipJsx(int start, int end, out int after)
            {
                after = start;
                // Require a balanced element before treating a TS angle bracket as JSX.
                var stop = Math.Min(end, start + 32768);
                Span<(int Start, int Length)> tags = stackalloc (int, int)[32];
                var depth = 0;
                for (var i = start; i < stop;)
                {
                    if (text[i] == '{') { i = SkipHole(i, stop, 0); continue; }
                    if (text[i++] != '<') continue;
                    if (i >= stop) return false;
                    var closing = text[i] == '/';
                    if (closing) i++;
                    var name = i;
                    while (i < stop && (IsNamePart(text[i]) || text[i] is '-' or '.' or ':')) i++;
                    var length = i - name;
                    if (i >= stop || length == 0 && text[i] != '>') return false;
                    if (closing)
                    {
                        if (depth == 0) return false;
                        var expected = tags[--depth];
                        if (!text.AsSpan(name, length).SequenceEqual(text.AsSpan(expected.Start, expected.Length))) return false;
                        while (i < stop && char.IsWhiteSpace(text[i])) i++;
                        if (i >= stop || text[i++] != '>') return false;
                    }
                    else
                    {
                        while (i < stop && text[i] != '>')
                        {
                            if (text[i] is '\'' or '"') i = SkipQuoted(i, stop);
                            else if (text[i] == '{') i = SkipHole(i, stop, 0);
                            else if (text[i] == '<') return false;
                            else i++;
                        }
                        if (i >= stop) return false;
                        if (text[i++ - 1] != '/')
                        {
                            if (depth == tags.Length) return false;
                            tags[depth++] = (name, length);
                        }
                    }
                    if (depth == 0) { after = i; return true; }
                }
                return false;
            }

            private static bool IsNameStart(char c) => char.IsLetter(c) || c is '_' or '$';
            private static bool IsNamePart(char c) => IsNameStart(c) || char.IsLetterOrDigit(c);
            private ReadOnlySpan<char> Text(Token t) => text.AsSpan(t.Start, t.End - t.Start);
            private ReadOnlySpan<char> Text(int i) => (uint)i < (uint)tokens.Count ? Text(tokens[i]) : default;
            private bool Is(int i, string word) => Text(i).SequenceEqual(word);
            private bool IsName(int i) => (uint)i < (uint)tokens.Count && tokens[i].Kind == Kind.Name;
            private string Name(int i) => Text(i).ToString();
            private bool BreakBefore(int i) => i > 0 && text.AsSpan(tokens[i - 1].End, tokens[i].Start - tokens[i - 1].End).IndexOfAny('\r', '\n') >= 0;
            private int Next(int i) => tokens[i].Match > i ? tokens[i].Match + 1 : i + 1;
            private int Match(int i) => (uint)i < (uint)tokens.Count ? tokens[i].Match : -1;

            private void ReadBinding(int i)
            {
                if (Is(i, "(") && Is(Match(i) + 1, "=>")) BindParameters(i);
                if (!IsName(i) || Is(i - 1, ".") || Is(i - 1, "?.")) return;
                var scope = scopes[i];
                if (Is(i, "import"))
                {
                    if (!IsName(i + 1) && !Is(i + 1, "{") && !Is(i + 1, "*")) return;
                    var j = i + 1;
                    while (j < tokens.Count && j - i < 80 && !Is(j, "from") && !Is(j, ";") &&
                           (j == i + 1 || !BreakBefore(j) || Text(j) is "," or "{" or "as" || Text(j - 1) is "," or "as")) j = Next(j);
                    if (!Is(j, "from") || j + 1 >= tokens.Count || tokens[j + 1].Kind != Kind.String) return;
                    var axios = Quoted(tokens[j + 1]) == "axios";
                    var at = i + 1;
                    if (at < j && IsName(at) && !Is(at, "type"))
                    {
                        Bind(scope, at, axios ? BindingKind.Axios : BindingKind.Unknown, default);
                        at += 2;
                    }
                    if (Is(at, "*") && Is(at + 1, "as") && IsName(at + 2)) Bind(scope, at + 2, BindingKind.Unknown, default);
                    if (Is(at, "{") && Match(at) > at)
                    {
                        for (var n = at + 1; n < Match(at); n++)
                        {
                            if (!IsName(n)) continue;
                            var alias = Is(n + 1, "as") && IsName(n + 2) ? n + 2 : n;
                            Bind(scope, alias, axios && Is(n, "default") ? BindingKind.Axios : BindingKind.Unknown, default);
                            n = alias;
                        }
                    }
                    return;
                }
                if ((Text(i) is "const" or "let" or "var") && !Is(i - 1, "as"))
                {
                    var j = i + 1;
                    while (IsName(j))
                    {
                        var at = j + 1;
                        if (Is(at, ":"))
                        {
                            for (at++; at < tokens.Count && !BreakBefore(at) && Text(at) is not ("=" or ";" or "," or ")"); at = Next(at)) { }
                        }
                        var end = Is(at, "=") ? StatementEnd(at + 1) : at;
                        Bind(scope, j, Is(i, "const") && Is(at, "=") ? BindingKind.Constant : BindingKind.Unknown, new(at + 1, end));
                        if (!Is(end, ",")) break;
                        j = end + 1;
                    }
                    if (Is(j, "{") || Is(j, "["))
                    {
                        for (var k = j + 1; k < Match(j) && k - j <= 512; k++)
                            if (IsName(k) && !Is(k + 1, ":")) Bind(scope, k, BindingKind.Unknown, default);
                    }
                    return;
                }
                if (Text(i) is "function" or "class")
                {
                    var at = Is(i + 1, "*") ? i + 2 : i + 1;
                    if (IsName(at)) Bind(scope, at++, BindingKind.Unknown, default);
                    if (Is(i, "function") && Is(at, "(")) BindParameters(at);
                }
                else if (Text(i) is not ("if" or "while" or "for" or "switch" or "with") && Is(i + 1, "(") &&
                         Is(Match(i + 1) + 1, "{") && Match(i + 1) > i + 1)
                    BindParameters(i + 1);
                else if (Is(i + 1, "=>")) Bind(Is(i + 2, "{") ? i + 2 : i + 1, i, BindingKind.Unknown, default);
            }

            private void BindParameters(int open)
            {
                var close = Match(open);
                if (close <= open) return;
                var body = close + 1;
                if (Is(body, "=>"))
                {
                    if (Is(body + 1, "{")) body++;
                }
                else if (!Is(body, "{")) return;
                foreach (var parameter in Parts(open + 1, close))
                {
                    var at = parameter.Start + (Is(parameter.Start, "...") ? 1 : 0);
                    if (IsName(at)) Bind(body, at, BindingKind.Unknown, default);
                    else if (Is(at, "{") || Is(at, "["))
                    {
                        for (var j = at + 1; j < Match(at); j++)
                            if (IsName(j) && !Is(j + 1, ":")) Bind(body, j, BindingKind.Unknown, default);
                    }
                }
            }

            private void Bind(int scope, int i, BindingKind kind, Expr initializer)
            {
                var key = (scope, Name(i));
                var entry = new Binding(kind, initializer, i);
                if (!bindings.TryAdd(key, entry) && bindings[key].Position != i) bindings[key] = new(BindingKind.Unknown, default, i);
            }

            private bool Find(int scope, string name, out (int Scope, string Name) key, out Binding binding)
            {
                for (var limit = 0; limit < 64; limit++)
                {
                    key = (scope, name);
                    if (bindings.TryGetValue(key, out binding)) return true;
                    if (scope < 0) return false;
                    scope = scopes[scope];
                }
                key = (-1, name);
                binding = new(BindingKind.Unknown, default, 0);
                return true;
            }

            private int StatementEnd(int start)
            {
                var i = start;
                for (; i < tokens.Count && i - start <= 512; i = Next(i))
                {
                    if (Text(i) is ";" or "," or "}" or ")" or "]") break;
                    if (i > start && BreakBefore(i) && Text(i) is not ("+" or "." or "?." or "(" or "[" or "as" or "satisfies") &&
                        Text(i - 1) is not ("+" or "." or "?." or "=>" or "?" or ":" or "=" or "&&" or "||" or "??")) break;
                }
                return i;
            }

            private IEnumerable<Expr> Parts(int start, int end)
            {
                var first = start;
                for (var i = start; i < end; i = Next(i))
                {
                    if (!Is(i, ",")) continue;
                    yield return new(first, i);
                    first = i + 1;
                }
                if (first < end) yield return new(first, end);
            }

            private Expr Trim(Expr expr)
            {
                for (var limit = 0; limit < DepthLimit && !expr.Empty; limit++)
                {
                    if (expr.End - expr.Start >= 3 && Is(expr.End - 2, "as") && Text(expr.End - 1) is "const" or "string" or "boolean" or "unknown" or "any")
                        expr = expr with { End = expr.End - 2 };
                    else if (expr.End - expr.Start >= 2 && Is(expr.End - 1, "!")) expr = expr with { End = expr.End - 1 };
                    else if (Is(expr.Start, "(") && Match(expr.Start) == expr.End - 1) expr = new(expr.Start + 1, expr.End - 1);
                    else break;
                }
                return expr;
            }

            private WebValue String(Expr expr, int depth, bool path = false)
            {
                expr = Trim(expr);
                if (depth >= DepthLimit || expr.Empty || tokens[expr.End - 1].End - tokens[expr.Start].Start > ValueLimit) return default;
                for (var i = expr.Start; i < expr.End; i = Next(i))
                {
                    if (!Is(i, "+")) continue;
                    var left = String(new(expr.Start, i), depth + 1, path);
                    var right = String(new(i + 1, expr.End), depth + 1, path);
                    return new(left.Text != null && right.Text != null && left.Text.Length + right.Text.Length <= ValueLimit ? left.Text + right.Text : null, left.Origin ?? right.Origin);
                }
                if (expr.End == expr.Start + 1)
                {
                    var token = tokens[expr.Start];
                    return token.Kind switch
                    {
                        Kind.String => new(Quoted(token)),
                        Kind.Template => Template(expr.Start, depth, path),
                        Kind.Name => Reference(Name(expr.Start), expr.Start, depth, path),
                        _ => default
                    };
                }
                var at = expr.Start;
                var key = Is(at, "process") && Is(at + 1, ".") && Is(at + 2, "env") && !Find(scopes[at], "process", out _, out _) ? at + 3
                    : Is(at, "import") && Is(at + 1, ".") && Is(at + 2, "meta") && Is(at + 3, ".") && Is(at + 4, "env") ? at + 5 : -1;
                if (key < 0) return default;
                if (key + 2 == expr.End && Is(key, ".") && IsName(key + 1)) return Setting(Name(key + 1));
                if (key + 3 == expr.End && Is(key, "[") && Is(key + 2, "]") && tokens[key + 1].Kind == Kind.String && Quoted(tokens[key + 1]) is { } bracketKey)
                    return Setting(bracketKey);
                return default;
            }

            private WebValue Reference(string name, int at, int depth, bool path)
            {
                if (!Find(scopes[at], name, out _, out var binding) || binding.Kind != BindingKind.Constant || binding.Position >= at)
                    return default;
                var result = String(binding.Initializer, depth + 1, path);
                return result with { Origin = result.Origin ?? name };
            }

            private WebValue Setting(string key) => key.Length is > 0 and <= 128 && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                ? new(setting(key), key) : default;

            private WebValue Template(int at, int depth, bool path)
            {
                var token = tokens[at];
                if (text[token.End - 1] != '`' || token.End <= token.Start + 1) return default;
                var end = token.End - 1;
                var builder = new StringBuilder();
                string? origin = null;
                for (var i = token.Start + 1; i < end; i++)
                {
                    var c = text[i];
                    if (c == '\\')
                    {
                        if (!AppendEscape(builder, ref i, end)) return default;
                        continue;
                    }
                    if (c != '$' || i + 1 == end || text[i + 1] != '{') { builder.Append(c); continue; }
                    var after = SkipHole(i + 1, end, 0);
                    if (after <= i + 3 || text[after - 1] != '}') return default;
                    var from = i + 2;
                    var to = after - 1;
                    while (from < to && char.IsWhiteSpace(text[from])) from++;
                    while (to > from && char.IsWhiteSpace(text[to - 1])) to--;
                    var expression = text.AsSpan(from, to - from);
                    var value = expression.Length >= 2 && (expression[0] is '\'' or '"') && SkipQuoted(from, to) == to
                        ? new WebValue(Quoted(new(Kind.String, from, to))) : Interpolation(expression, at, depth, path);
                    origin ??= value.Origin;
                    if (value.Text != null) builder.Append(value.Text);
                    else if (path && ContainsQueryOrFragment(builder)) return new(builder.ToString(), origin);
                    else if (path && SimpleName(expression) && HasRequestPath(builder) && (after == end || text[after] is '/' or '?' or '#')) builder.Append("{id}");
                    else return new(null, origin);
                    if (builder.Length > ValueLimit) return new(null, origin);
                    i = after - 1;
                }
                return new(builder.ToString(), origin);
            }

            private WebValue Interpolation(ReadOnlySpan<char> expression, int at, int depth, bool path)
            {
                if (expression.StartsWith("import.meta.env.", StringComparison.Ordinal)) return Setting(expression[16..].ToString());
                if (expression.StartsWith("process.env.", StringComparison.Ordinal) && !Find(scopes[at], "process", out _, out _))
                    return Setting(expression[12..].ToString());
                return SimpleName(expression) ? Reference(expression.ToString(), at, depth, path) : default;
            }

            private static bool SimpleName(ReadOnlySpan<char> expression)
            {
                if (expression.IsEmpty || !IsNameStart(expression[0])) return false;
                foreach (var c in expression)
                    if (!IsNamePart(c)) return false;
                return true;
            }

            private static bool HasRequestPath(StringBuilder builder)
            {
                if (builder.Length == 0 || builder[^1] != '/') return false;
                var prefix = builder.ToString().AsSpan();
                var scheme = prefix.IndexOf("://", StringComparison.Ordinal);
                if (scheme >= 0) return prefix[(scheme + 3)..].IndexOf('/') > 0;
                return prefix.Length > 1 && !prefix.StartsWith("//", StringComparison.Ordinal) && !prefix.Contains(':');
            }

            private static bool ContainsQueryOrFragment(StringBuilder builder)
            {
                foreach (var chunk in builder.GetChunks())
                    if (chunk.Span.IndexOfAny('?', '#') >= 0) return true;
                return false;
            }

            private string? Quoted(Token token)
            {
                if (token.End <= token.Start + 1 || text[token.End - 1] != text[token.Start]) return null;
                var span = text.AsSpan(token.Start + 1, token.End - token.Start - 2);
                if (span.Length > ValueLimit) return null;
                if (!span.Contains('\\')) return span.ToString();
                var builder = new StringBuilder(span.Length);
                for (var i = token.Start + 1; i < token.End - 1; i++)
                {
                    if (text[i] != '\\') builder.Append(text[i]);
                    else if (!AppendEscape(builder, ref i, token.End - 1)) return null;
                }
                return builder.ToString();
            }

            private bool AppendEscape(StringBuilder builder, ref int i, int end)
            {
                if (++i >= end) return false;
                var c = text[i];
                if (c is '\r' or '\n')
                {
                    if (c == '\r' && i + 1 < end && text[i + 1] == '\n') i++;
                    return true;
                }
                if (c is 'x' or 'u')
                {
                    var count = c == 'x' ? 2 : 4;
                    if (i + count >= end || !ushort.TryParse(text.AsSpan(i + 1, count), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var code)) return false;
                    builder.Append((char)code);
                    i += count;
                    return true;
                }
                if (char.IsAsciiDigit(c)) return false;
                builder.Append(c switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v', _ => c });
                return true;
            }

            private Options ReadOptions(Expr expr, int depth)
            {
                expr = Trim(expr);
                if (expr.Empty || depth >= DepthLimit || tokens[expr.End - 1].End - tokens[expr.Start].Start > 8192) return Options.Unknown;
                var at = expr.Start;
                if (expr.End == at + 1)
                {
                    if (Text(at) is "undefined" or "null") return default;
                    if (IsName(at) && Find(scopes[at], Name(at), out var key, out var binding) && binding.Kind == BindingKind.Constant && binding.Position < at)
                    {
                        if (mutatedOptions.TryGetValue(key, out var write) && (write < at || key.Scope != scopes[at])) return Options.Unknown;
                        return ReadOptions(binding.Initializer, depth + 1);
                    }
                }
                if (!Is(at, "{") || Match(at) != expr.End - 1) return Options.Unknown;
                var options = default(Options);
                foreach (var part in Parts(at + 1, expr.End - 1))
                {
                    if (part.Empty) continue;
                    var start = part.Start;
                    if (Text(start) is "..." or "[") { options = Options.Unknown; continue; }
                    var name = IsName(start) ? Name(start) : tokens[start].Kind == Kind.String ? Quoted(tokens[start]) : null;
                    var value = Is(start + 1, ":") ? new(start + 2, part.End) : new Expr(start, part.End);
                    switch (name)
                    {
                        case "url": options = options with { Url = new(true, String(value, depth + 1, true)) }; break;
                        case "method": options = options with { Method = new(true, String(value, depth + 1)) }; break;
                        case "baseURL": options = options with { Base = new(true, String(value, depth + 1)) }; break;
                        case "allowAbsoluteUrls": options = options with { Absolute = Boolean(value) }; break;
                    }
                    if (Text(start) is "get" or "set" && IsName(start + 1)) options = Options.Unknown;
                }
                return options;
            }

            private Option Boolean(Expr expr)
            {
                expr = Trim(expr);
                return new(true, new(expr.End == expr.Start + 1 && Text(expr.Start) is "true" or "false" ? Name(expr.Start) : null));
            }

            private static Option Overlay(Option original, Option next) => next.Present ? next : original;

            private bool TryClient(int at, int depth, out Client client)
            {
                client = default;
                if (depth >= DepthLimit || !IsName(at)) return false;
                var name = Name(at);
                var hasBinding = Find(scopes[at], name, out var key, out var binding);
                if (!hasBinding && name != "axios") return false;
                if (hasBinding && binding.Kind != BindingKind.Axios &&
                    (binding.Kind != BindingKind.Constant || binding.Position >= at || !TryClient(binding.Initializer, depth + 1, out client))) return false;
                if (defaults.TryGetValue((key.Scope, key.Name, "baseURL"), out var basis) && (basis.Token < at || scopes[at] != key.Scope))
                    client = client with { Base = new(true, basis.Traceable && basis.Token < at ? String(basis.Value, depth + 1) : default) };
                if (defaults.TryGetValue((key.Scope, key.Name, "allowAbsoluteUrls"), out var absolute) && (absolute.Token < at || scopes[at] != key.Scope))
                    client = client with { Absolute = absolute.Traceable && absolute.Token < at ? Boolean(absolute.Value) : new(true, default) };
                return true;
            }

            private bool TryClient(Expr expr, int depth, out Client client)
            {
                expr = Trim(expr);
                client = default;
                var at = expr.Start;
                if (depth >= DepthLimit || expr.Empty) return false;
                if (expr.End == at + 1) return TryClient(at, depth, out client);
                if (expr.End == at + 4 && Is(at, "require") && Is(at + 1, "(") && Is(at + 3, ")") && tokens[at + 2].Kind == Kind.String &&
                    Quoted(tokens[at + 2]) == "axios" && !Find(scopes[at], "require", out _, out _)) return true;
                if (!Is(at + 1, ".") || !Is(at + 2, "create") || !Is(at + 3, "(") || Match(at + 3) != expr.End - 1 ||
                    !TryClient(at, depth + 1, out client)) return false;
                var options = expr.End == at + 5 ? default : ReadOptions(new(at + 4, expr.End - 1), depth + 1);
                client = new(Overlay(client.Base, options.Base), Overlay(client.Absolute, options.Absolute));
                return true;
            }

            private void ReadWrites(int i)
            {
                if (!IsName(i) || Text(i - 1) is "." or "?.") return;
                var propertyWrite = Is(i + 1, ".") && Is(i + 3, "=") || Is(i + 1, "[") && Match(i + 1) > i + 1 && Is(Match(i + 1) + 1, "=");
                var defaultWrite = Is(i + 1, ".") && Is(i + 2, "defaults") && Is(i + 3, ".") &&
                    (Text(i + 4) is "baseURL" or "allowAbsoluteUrls") && Is(i + 5, "=");
                if (!propertyWrite && !defaultWrite) return;
                var name = Name(i);
                if (!Find(scopes[i], name, out var key, out _) && name != "axios") return;
                if (propertyWrite) mutatedOptions.TryAdd(key, i);
                if (!defaultWrite) return;
                var property = (key.Scope, key.Name, Name(i + 4));
                var start = i + 6;
                var standalone = i == 0 || Text(i - 1) is ";" or "{" || BreakBefore(i) && Text(i - 1) is not (")" or "else");
                if (!defaults.TryAdd(property, new(i, standalone && scopes[i] == key.Scope, new(start, StatementEnd(start)))))
                    defaults[property] = defaults[property] with { Traceable = false };
            }

            private int CallArguments(int at)
            {
                if (Is(at, "<"))
                {
                    var levels = 1;
                    var start = ++at;
                    for (; at < tokens.Count && at - start < 80; at = Next(at))
                    {
                        if (Is(at, "<")) levels++;
                        if (Is(at, ">") && --levels == 0) { at++; break; }
                        if (Text(at) is ";" or "=" or "}") return -1;
                    }
                    if (levels != 0) return -1;
                }
                return Is(at, "(") && Match(at) > at ? at : -1;
            }

            private static string? Verb(ReadOnlySpan<char> text) => text is "get" or "post" or "put" or "patch" or "delete" or "head" or "options" ? text.ToString() : null;

            private void ReadSend(int i)
            {
                if (!IsName(i) || Text(i - 1) is "." or "?." or "function" or "new") return;
                var at = i + 1;
                var native = Is(i, "fetch") && !Find(scopes[i], "fetch", out _, out _);
                if (!native && (Text(i) is "window" or "globalThis" or "self") && Is(i + 1, ".") && Is(i + 2, "fetch") &&
                    !Find(scopes[i], Name(i), out _, out _)) { native = true; at += 2; }
                var client = default(Client);
                string? method = null;
                var isRequest = false;
                if (!native)
                {
                    if (Is(at, ".") && Is(at + 1, "create"))
                    {
                        var create = CallArguments(at + 2);
                        if (create < 0) return;
                        at = Match(create) + 1;
                        if (Text(at) is not ("." or "(") || !TryClient(new Expr(i, at), 0, out client)) return;
                    }
                    else
                    {
                        if (Text(at) is not ("." or "(" or "<")) return;
                        if (Is(at, ".") && !Is(at + 1, "request") && Verb(Text(at + 1)) == null) return;
                        if (!TryClient(i, 0, out client)) return;
                    }
                    if (Is(at, "."))
                    {
                        isRequest = Is(at + 1, "request");
                        method = Verb(Text(at + 1));
                        if (!isRequest && method == null) return;
                        at += 2;
                    }
                }
                var open = CallArguments(at);
                if (open < 0 || Match(open) == open + 1 || Is(Match(open) + 1, "{") && !BreakBefore(Match(open) + 1)) return;
                Span<Expr> args = stackalloc Expr[3];
                var count = 0;
                foreach (var expr in Parts(open + 1, Match(open)))
                {
                    if (count == args.Length) break;
                    args[count++] = expr;
                }
                if (count == 0 || args[0].Empty) return;
                var options = default(Options);
                var target = default(WebValue);
                if (!native && method == null && count == 1)
                {
                    if (!isRequest) target = String(args[0], 0, true);
                    if (target.Text == null)
                    {
                        options = ReadOptions(args[0], 0);
                        if (options.Url.Present && (options.Url.Value.Text != null || options.Url.Value.Origin != null)) target = options.Url.Value;
                    }
                }
                else
                {
                    if (isRequest) return;
                    var optionIndex = method is "post" or "put" or "patch" ? 2 : 1;
                    if (count > optionIndex && !args[optionIndex].Empty) options = ReadOptions(args[optionIndex], 0);
                    target = String(args[0], 0, true);
                }
                method ??= options.Method.Present ? options.Method.Value.Text : "GET";
                if (!native) target = ResolveAxios(target, Overlay(client.Base, options.Base), Overlay(client.Absolute, options.Absolute));
                record(tokens[i].Start, method, target);
            }

            private static WebValue ResolveAxios(WebValue target, Option basis, Option absolute)
            {
                if (target.Text is not { Length: > 0 } url) return new(null, target.Origin ?? basis.Value.Origin);
                var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
                var firstSeparator = url.AsSpan().IndexOfAny('/', '?', '#');
                var isAbsolute = url.StartsWith("//", StringComparison.Ordinal) || schemeEnd > 0 && schemeEnd < firstSeparator;
                if (isAbsolute && (!absolute.Present || absolute.Value.Text == "true")) return target;
                if (isAbsolute && absolute.Value.Text == null) return new(null, target.Origin ?? basis.Value.Origin);
                if (basis.Value.Text is not { Length: > 0 } baseUrl) return basis.Present ? new(null, target.Origin ?? basis.Value.Origin) : target;
                if (baseUrl.Contains('?') || baseUrl.Contains('#') || baseUrl.Length + url.Length >= ValueLimit ||
                    !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                    !baseUrl.Contains("://", StringComparison.Ordinal)) return new(null, basis.Value.Origin);
                return new(baseUrl.TrimEnd('/') + "/" + url.TrimStart('/'), basis.Value.Origin ?? target.Origin);
            }
        }
    }
}
