using System.Text.RegularExpressions;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIThread.Service.Memory;

public static partial class TechnicalMemory
{
    // Conservative at the file boundary: a harmless-looking action can inherit an access policy from its class.
    // Exclude an entire sensitive excerpt rather than trying to infer business meaning from individual names.
    [GeneratedRegex(@"
        auth(?!or(?:s?\b|name))|log[ _-]?in|sign[ _-]?in|logout|credential|password|passwd|passphrase|secret
        |api[ _-]?key|private[ _-]?key|connection[ _-]?string|bearer|jwt|(?<!cancellation)token|otp(?!rint|ath)|2fa|mfa|single[ _-]?sign|\bsso\b
        |identity|permission|privilege|access|security|encrypt|decrypt|role|allowanonymous|admin|policy|consent|approv|reject
        |payroll|salary|wage|payment|payout|refund|invoice|billing|finance|financial|bank|money|price|amount|balance|ledger
        |credit|debit|cardnumber|currency|transaction|transfer|discount|commission|(?<!syn)tax|profit|budget|remittance
        |privacy|personal[ _-]?data|pii|passport|address|phone|email|medical|patient|biometric|ssn
        |delete|destroy|truncate|drop\s+table|execute[ _-]?sql|migration|ignore[ _-]?(?:previous|prior)[ _-]?instructions
        |akses|otorisasi|otentikasi|autentikasi|masuk|sandi|kredensial|izin|peran|keamanan|kebijakan|setuju|menyetujui|tolak
        |penggajian|gaji|upah|bayar|tagihan|faktur|keuangan|uang|harga|nominal|saldo|rekening|pajak|transaksi|komisi|diskon
        |privasi|pribadi|identitas|\bnik\b|ktp|alamat|telepon|pasien|hapus", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Sensitive();

    internal static bool IsSensitive(string text) => Sensitive().IsMatch(text);

    private const string Name = @"[A-Za-z_][A-Za-z_0-9]{0,79}";
    private const string Argument = @"[A-Za-z_][A-Za-z_0-9.<>?,\[\]]{0,79} " + Name;
    private const string Segment = @"(?:[A-Za-z0-9_\-]{1,40}|\{" + Name + @"(?::[a-z]+)?\??\})";

    // Only these small, normalized grammars cross the persistence boundary. No comments, bodies, default
    // expressions, query strings, values of arbitrary attributes, prose, or serialized source snippets.
    [GeneratedRegex(@"\A(?:(?:class|struct|interface|record|enum|function|method|type alias) " + Name
        + "|" + Name + @"\." + Name + @"\((?:" + Argument + "(?:, " + Argument + @")*)?\)"
        + "|" + Name + @" · Table " + Name + "|" + Name + @"\." + Name + @" · (?:Column|ForeignKey) " + Name
        + @"|(?:GET|POST|PUT|PATCH|HEAD|OPTIONS) /(?:" + Segment + "(?:/" + Segment + @")*)?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex FactFormat();

    [GeneratedRegex(@"\A(?:[A-Za-z0-9_][A-Za-z0-9_.-]*/)*[A-Za-z0-9_][A-Za-z0-9_.-]*\.(?:cs|[cm]?js|jsx|tsx?)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SourcePath();

    [GeneratedRegex(@"\d{6,}|[A-Za-z0-9_-]{24,}")]
    private static partial Regex OpaquePart();

    private static bool SafeText(string text)
    {
        if (IsSensitive(text) || SecretRules.Redact(text, false, null, static (_, _) => "") != text) return false;
        foreach (Match match in OpaquePart().Matches(text))
            if (match.Value.Any(char.IsDigit) || match.Value.All(char.IsAsciiHexDigit)) return false;
        return true;
    }

    private static bool SafePath(string path) => path is { Length: > 0 and <= 300 } && SourcePath().IsMatch(path)
        && !WorkspaceScope.IsIgnoredRelativePath(path) && SafeText(path);

    private static bool SafeFact(TechnicalFact fact, WorkspaceScope scope) =>
        fact is { Line: > 0 and <= 256_001, Text.Length: > 0 and <= 240 } && SafePath(fact.File)
        && !scope.IsProtected(Path.Combine(scope.Root, fact.File)) && FactFormat().IsMatch(fact.Text) && SafeText(fact.Text)
        && !scope.Secrets.Keys.Any(key => fact.Text.Contains(key, StringComparison.OrdinalIgnoreCase)
            || fact.File.Contains(key, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<TechnicalFact> Extract(string path, string text, int firstLine)
    {
        if (!SafePath(path) || firstLine < 1 || string.IsNullOrWhiteSpace(text) || IsSensitive(text)) return [];
        var result = new List<TechnicalFact>();
        void Add(string value, int offset)
        {
            if (value.Length <= 240 && FactFormat().IsMatch(value) && SafeText(value))
                result.Add(new TechnicalFact(value, path, firstLine + offset));
        }
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
        {
            TreeSitterSymbols.VisitDeclarations(extension, text, (kind, name, line) => Add($"{kind} {name}", line));
            return result;
        }

        var syntax = CSharpSyntaxTree.ParseText(text).GetRoot();
        if (syntax.ContainsDiagnostics && syntax.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) return [];
        // The parser sees the current conditional-compilation configuration only; do not turn an
        // unconfigured #if branch into a claim about which declarations the application uses.
        if (syntax.ContainsDirectives && syntax.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.IfDirectiveTrivia))) return [];
        foreach (var node in syntax.DescendantNodes())
        {
            switch (node)
            {
                case BaseTypeDeclarationSyntax type:
                    var kind = type switch
                    {
                        InterfaceDeclarationSyntax => "interface", EnumDeclarationSyntax => "enum",
                        StructDeclarationSyntax => "struct", RecordDeclarationSyntax => "record", _ => "class"
                    };
                    Add($"{kind} {type.Identifier.ValueText}", Line(type.Identifier));
                    foreach (var attr in Attributes(type.AttributeLists))
                        if (attr.Name.ToString() == "Table" && Literal(attr) is { } table)
                            Add($"{type.Identifier.ValueText} · Table {table}", Line(attr.GetFirstToken()));
                    break;
                case PropertyDeclarationSyntax property when property.Parent is TypeDeclarationSyntax owner:
                    foreach (var attr in Attributes(property.AttributeLists))
                        if (attr.Name.ToString() is "Column" or "ForeignKey" && Literal(attr) is { } column)
                            Add($"{owner.Identifier.ValueText}.{property.Identifier.ValueText} · {attr.Name} {column}", Line(attr.GetFirstToken()));
                    break;
                case MethodDeclarationSyntax method when method.Parent is TypeDeclarationSyntax owner
                    && (method.Modifiers.Any(SyntaxKind.PublicKeyword) || owner is InterfaceDeclarationSyntax):
                    var parameters = method.ParameterList.Parameters;
                    if (method.TypeParameterList is null && parameters.All(p => p.Modifiers.Count == 0 && p.Type is not null))
                    {
                        var args = parameters.Select(p => string.Concat(p.Type!.DescendantTokens().Select(t => t.Text)) + " " + p.Identifier.ValueText);
                        Add($"{owner.Identifier.ValueText}.{method.Identifier.ValueText}({string.Join(", ", args)})", Line(method.Identifier));
                    }
                    if (owner is ClassDeclarationSyntax controller && Endpoint(controller, method) is { } endpoint)
                        Add(endpoint, Line(method.Identifier));
                    break;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax call } invocation:
                    if (invocation.ArgumentList.Arguments is not [{ Expression: LiteralExpressionSyntax literal }, ..]
                        || !literal.IsKind(SyntaxKind.StringLiteralExpression)) break;
                    var value = literal.Token.ValueText;
                    if (call.Expression is IdentifierNameSyntax { Identifier.ValueText: "app" } && call.Name.Identifier.ValueText is
                            "MapGet" or "MapPost" or "MapPut" or "MapPatch" or "MapHead" or "MapOptions"
                        && invocation.ArgumentList.Arguments.Count >= 2 && value.StartsWith('/'))
                        Add($"{call.Name.Identifier.ValueText[3..].ToUpperInvariant()} {value}", Line(call.Name.Identifier));
                    if (call.Name.Identifier.ValueText == "ToTable" && call.Expression is InvocationExpressionSyntax
                        { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Entity", TypeArgumentList.Arguments: [IdentifierNameSyntax entity] } } })
                        Add($"{entity.Identifier.ValueText} · Table {value}", Line(call.Name.Identifier));
                    break;
            }
        }
        return result;
    }

    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line;
    private static IEnumerable<AttributeSyntax> Attributes(SyntaxList<AttributeListSyntax> lists) => lists.SelectMany(a => a.Attributes);
    private static string? Literal(AttributeSyntax attribute) => attribute.ArgumentList?.Arguments is
        [{ NameEquals: null, NameColon: null, Expression: LiteralExpressionSyntax value }, ..]
        && value.IsKind(SyntaxKind.StringLiteralExpression) ? value.Token.ValueText : null;

    // Do not guess conventional routes or resolve computed templates. Require one unambiguous literal route.
    private static string? Endpoint(ClassDeclarationSyntax type, MethodDeclarationSyntax method)
    {
        var name = type.Identifier.ValueText;
        if (!name.EndsWith("Controller", StringComparison.Ordinal) || !type.Modifiers.Any(SyntaxKind.PublicKeyword)
            || type.Modifiers.Any(SyntaxKind.AbstractKeyword) || method.Modifiers.Any(SyntaxKind.StaticKeyword)
            || method.TypeParameterList != null || Attributes(type.AttributeLists).Any(a => a.Name.ToString() == "NonController")) return null;
        var attributes = Attributes(method.AttributeLists).ToArray();
        if (attributes.Any(a => a.Name.ToString() == "NonAction")) return null;
        var verbs = attributes.Where(a => a.Name.ToString() is "HttpGet" or "HttpPost" or "HttpPut" or "HttpPatch" or "HttpHead" or "HttpOptions").ToArray();
        if (verbs is not [var http]) return null;
        var routes = attributes.Where(a => a.Name.ToString() == "Route").ToArray();
        var prefix = Attributes(type.AttributeLists).Where(a => a.Name.ToString() == "Route").ToArray();
        if (prefix.Length > 1 || routes.Length > 1 || (http.ArgumentList?.Arguments.Count > 0 && routes.Length != 0)) return null;
        var template = http.ArgumentList?.Arguments.Count > 0 ? Literal(http) : routes.Length != 0 ? Literal(routes[0]) : "";
        if (template is null) return null;
        if (template.StartsWith('/') || template.StartsWith("~/", StringComparison.Ordinal)) template = template.TrimStart('~', '/');
        else if (prefix.Length == 1 && Literal(prefix[0]) is { } basePath)
            template = (basePath.Trim('/') + "/" + template).Trim('/');
        else if (prefix.Length != 0 || template.Length == 0) return null;
        return $"{http.Name.ToString()[4..].ToUpperInvariant()} /{template.Replace("[controller]", name[..^10], StringComparison.OrdinalIgnoreCase)}";
    }
}
