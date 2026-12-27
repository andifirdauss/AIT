using System.Collections.Concurrent;
using TreeSitter;

namespace AIThread.Service.Workspace;

// find_symbol declarations for JavaScript (always) and TypeScript/TSX (pilot, AIThread:WorkspaceSearch:TypeScriptTreeSitter)
// from a Tree-sitter syntax tree. Null = no parser for this file (unsupported extension, pilot off, native grammar
// missing), and the caller uses SymbolPatterns. A tree with syntax errors still gives what it parsed; when nothing in
// it matches, the patterns get the file too (benchmark: a TypeScript alias in a file the grammar half-parses).
internal static class TreeSitterSymbols
{
    private const int MaxSignature = 200;

    private static readonly ConcurrentDictionary<string, Lazy<Language?>> Languages = new(StringComparer.Ordinal);

    private static readonly HashSet<string> FunctionValues = new(StringComparer.Ordinal)
        { "function_expression", "function", "arrow_function", "generator_function" };

    private static readonly HashSet<string> TypeDeclarations = new(StringComparer.Ordinal)
        { "class_declaration", "abstract_class_declaration", "class", "interface_declaration" };

    public static IReadOnlyList<SymbolDeclaration>? FindDeclarations(string extension, string content, string name, bool typescript)
    {
        if (GrammarOf(extension, typescript) is not { } grammar || LanguageFor(grammar) is not { } language) return null;

        using var parser = new Parser(language);
        using var tree = parser.Parse(content);
        if (tree is null) return null;

        var lines = WorkspaceTools.SplitLines(content);
        var result = new List<SymbolDeclaration>();
        var pending = new Stack<Node>();
        pending.Push(tree.RootNode);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (Declaration(node, name) is { } kind)
            {
                var line = node.StartPosition.Row + 1;
                result.Add(new SymbolDeclaration(line, kind, Signature(lines, line), Container(node)));
            }
            var children = node.NamedChildren;
            for (var i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        }

        if (result.Count == 0 && tree.RootNode.HasError) return null;
        result.Sort((a, b) => a.Line.CompareTo(b.Line));
        return result;
    }

    internal static IReadOnlyList<int>? FindCallLines(string extension, string content, string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (GrammarOf(extension, typescript: true) is not { } grammar || LanguageFor(grammar) is not { } language) return null;

        try
        {
            using var parser = new Parser(language);
            using var tree = parser.Parse(content);
            cancellationToken.ThrowIfCancellationRequested();
            if (tree is null) return null;

            var call = language.GetSymbolIdFromName("call_expression", isNamed: true);
            var typeQuery = language.GetSymbolIdFromName("type_query", isNamed: true);
            HashSet<int>? lines = null;
            using var cursor = tree.Walk();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = cursor.CurrentNode;
                // Do not count calls fabricated during recovery or TypeScript typeof type queries.
                if (!node.IsError && node.TypeId != typeQuery)
                {
                    if (node.TypeId == call && !node.HasError && CallName(node, content, name) is { } callee)
                        (lines ??= []).Add(callee.StartPosition.Row + 1);

                    if (cursor.GotoFirstChild()) continue;
                }
                if (!MoveToNextBranch(cursor)) break;
            }

            if (lines is null) return [];
            var result = lines.ToArray();
            Array.Sort(result);
            return result;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                                       or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool MoveToNextBranch(TreeCursor cursor)
    {
        do
        {
            if (cursor.GotoNextSibling()) return true;
        } while (cursor.GotoParent());
        return false;
    }

    private static Node? CallName(Node call, string content, string name)
    {
        if (call.GrammarName == "_type_query_call_expression_in_type_annotation") return null;

        // The grammar also uses call_expression for tagged templates; this search is for calls with parentheses.
        if (call.GetChildForField("arguments") is not { Type: "arguments" }) return null;

        var callee = call.GetChildForField("function");
        while (callee is { Type: "parenthesized_expression" or "non_null_expression" or "instantiation_expression" })
        {
            callee = callee.FirstNamedChild;
            while (callee is { IsExtra: true }) callee = callee.NextNamedSibling;
        }

        switch (callee)
        {
            case { Type: "member_expression" }:
                callee = callee.GetChildForField("property");
                if (callee is not { Type: "property_identifier" or "private_property_identifier" }) return null;
                break;
            case { Type: "subscript_expression" }:
                if (callee.GetChildForField("index") is not { Type: "string" } key) return null;
                // Only directly written string keys, not computed keys or escaped spellings.
                var literal = Spelling(content, key);
                return literal.Length >= 2 && literal.IndexOf('\\') < 0 && literal[1..^1].SequenceEqual(name) ? key : null;
            case { Type: "identifier" }:
                break;
            default:
                return null;
        }

        return Spelling(content, callee).SequenceEqual(name) ? callee : null;
    }

    private static ReadOnlySpan<char> Spelling(string content, Node node)
    {
        var start = node.StartIndex;
        return content.AsSpan(start, node.EndIndex - start);
    }

    // Index only identifiers from a complete syntax tree. Never copy an initializer, comment or string key.
    internal static void VisitDeclarations(string extension, string text, Action<string, string, int> visit)
    {
        if (GrammarOf(extension, typescript: true) is not { } grammar || LanguageFor(grammar) is not { } language) return;
        using var parser = new Parser(language);
        using var tree = parser.Parse(text);
        if (tree is null || tree.RootNode.HasError) return;
        using var cursor = tree.Walk();
        do
        {
            var node = cursor.CurrentNode;
            if (node.GetChildForField("name") is { Type: "identifier" or "type_identifier" or "property_identifier" } name)
            {
                var kind = Declaration(node, name.Text);
                if (kind is "function" or "class" or "interface" or "method" or "enum" or "type alias")
                    visit(kind, name.Text, name.StartPosition.Row);
            }
        } while (cursor.GotoFirstChild() || MoveToNextBranch(cursor));
    }

    private static string? GrammarOf(string extension, bool typescript) => extension.ToLowerInvariant() switch
    {
        ".js" or ".mjs" or ".cjs" or ".jsx" => "JavaScript",
        ".ts" when typescript => "TypeScript",
        ".tsx" when typescript => "Tsx",
        _ => null
    };

    // TreeSitter.DotNet loads tree-sitter-<name>.dll next to the app or under runtimes/<rid>/native. A missing or
    // broken native library leaves the patterns in charge for the rest of the process.
    private static Language? LanguageFor(string grammar) =>
        Languages.GetOrAdd(grammar, g => new Lazy<Language?>(() =>
        {
            try
            {
                return new Language(g);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                                           or InvalidOperationException or ArgumentException or IOException)
            {
                return null;
            }
        })).Value;

    // The kind of a declaration of name, or null.
    private static string? Declaration(Node node, string name)
    {
        switch (node.Type)
        {
            case "function_declaration" or "generator_function_declaration" or "function_signature":
                return NameIs(node, name) ? "function" : null;
            case "class_declaration" or "abstract_class_declaration":
                return NameIs(node, name) ? "class" : null;
            case "interface_declaration":
                return NameIs(node, name) ? "interface" : null;
            case "type_alias_declaration":
                return NameIs(node, name) ? "type alias" : null;
            case "enum_declaration":
                return NameIs(node, name) ? "enum" : null;
            case "method_definition" or "method_signature" or "abstract_method_signature":
                return NameIs(node, name) ? (KeyText(node) == "constructor" ? "constructor" : "method") : null;
            case "property_signature":
                return NameIs(node, name) ? "property" : null;
            case "public_field_definition" or "field_definition":
                return NameIs(node, name) || KeyIs(node.GetChildForField("property"), name) ? "field" : null;
            case "variable_declarator":
                if (!NameIs(node, name)) return null;
                return node.GetChildForField("value") is { } value && FunctionValues.Contains(value.Type) ? "function" : "variable";
            // { init: function () {…} } and { init() {…} } (the second is a method_definition).
            case "pair":
                return KeyIs(node.GetChildForField("key"), name) && node.GetChildForField("value") is { } pairValue
                       && FunctionValues.Contains(pairValue.Type) ? "method" : null;
            // window.setChooseLOV = function (…) {…}; Foo.prototype.bar = () => …
            case "assignment_expression":
                return node.GetChildForField("left") is { Type: "member_expression" } left
                       && KeyIs(left.GetChildForField("property"), name)
                       && node.GetChildForField("right") is { } right && FunctionValues.Contains(right.Type) ? "function" : null;
            default:
                return null;
        }
    }

    private static bool NameIs(Node node, string name) => KeyIs(node.GetChildForField("name"), name);

    private static string? KeyText(Node node) => node.GetChildForField("name") is { } key ? Unquote(key.Text) : null;

    private static bool KeyIs(Node? key, string name) => key is not null && string.Equals(Unquote(key.Text), name, StringComparison.Ordinal);

    private static string Unquote(string text) => text.Length >= 2 && text[0] is '"' or '\'' && text[^1] == text[0] ? text[1..^1] : text;

    // The type a member belongs to; for an object literal method, the variable or property the object is assigned to;
    // for "a.b = function", the object a.b hangs on.
    private static string? Container(Node node)
    {
        if (node.Type == "assignment_expression")
            return node.GetChildForField("left")?.GetChildForField("object")?.Text;

        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (TypeDeclarations.Contains(parent.Type))
                return parent.GetChildForField("name")?.Text;
            if (parent.Type == "object" && node.Type is "pair" or "method_definition")
            {
                return parent.Parent switch
                {
                    { Type: "variable_declarator" } holder => holder.GetChildForField("name")?.Text,
                    { Type: "assignment_expression" } holder => holder.GetChildForField("left")?.Text,
                    { Type: "pair" } holder => holder.GetChildForField("key") is { } key ? Unquote(key.Text) : null,
                    _ => null
                };
            }
            // A function body ends the search: its locals do not belong to an outer type.
            if (parent.Type is "statement_block") return null;
        }
        return null;
    }

    private static string Signature(string[] lines, int line)
    {
        var text = line <= lines.Length ? lines[line - 1].Trim() : string.Empty;
        return text.Length <= MaxSignature ? text : text[..MaxSignature] + "…";
    }
}
