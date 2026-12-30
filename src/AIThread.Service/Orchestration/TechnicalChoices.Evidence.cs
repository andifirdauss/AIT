using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIThread.Service.Orchestration;

internal static partial class TechnicalChoices
{
    private sealed record Evidence(string Key, string Stamp, string[] Values, string? Preferred);
    private static readonly string[] Cases = ["PascalCase", "camelCase", "snake_case"];
    private static readonly string[] Bodies = ["expression", "block"];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static string? ReadSmall(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is 0 or > 128 * 1024 || !ThreadArtifactPaths.SingleLink(stream.SafeFileHandle)) return null;
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        var offset = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        return Utf8.GetString(bytes, offset, bytes.Length - offset);
    }

    private static Evidence? Inspect(PlannerInput input, string kind, string file, ISecretGuard guard, CancellationToken token)
    {
        var scope = input.Scope;
        var project = input.Project;
        if (project.ProjectId == Guid.Empty || project.ProjectId != input.Request.ProjectId || scope.Root != Path.TrimEndingDirectorySeparator(project.RootPath)
            || !EvidencePath().IsMatch(file) || (kind == "test_library"
                ? !file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(file) != "package.json"
                : !WorkflowPaths.IsDirectFile(file, copyOnly: false))
            || !scope.TryResolve(file, out var full, out _) || scope.ToRelative(full) != file || scope.IsIgnoredPath(file)
            || !ThreadArtifactPaths.CanArchive(scope, full)) return null;
        try
        {
            token.ThrowIfCancellationRequested();
            var policy = SecretPolicy.Load(scope.Root);
            if (policy.Denies(file) || ReadSmall(full) is not { } text || text.Contains('\0') || TechnicalMemory.IsSensitive(text)
                || !guard.CanPrepare(full, text, policy.Keys)) return null;
            var extension = Path.GetExtension(file).ToLowerInvariant();
            var key = EvidenceFile.Hash($"{project.ProjectId:N}\n{project.Key}\n{scope.Root}\n{Path.GetDirectoryName(file)}\n{extension}\n{kind}");
            var stamp = EvidenceFile.Hash(text);
            if (kind == "test_library")
            {
                var library = extension == ".csproj" ? DotNetLibrary(text) : NodeLibrary(text);
                return library is null ? null : new(key, stamp, [library], library);
            }

            string? first = null;
            var count = 0;
            var mixed = false;
            void Observe(string? style)
            {
                if (style is null || count > 0 && first != style) mixed = true;
                first ??= style;
                count++;
            }

            if (extension == ".cs")
            {
                var root = CSharpSyntaxTree.ParseText(text, cancellationToken: token).GetRoot(token);
                if (root.ContainsDiagnostics || root.ContainsDirectives && root.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.IfDirectiveTrivia))) return null;
                foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (!method.Modifiers.Any(SyntaxKind.PrivateKeyword) || method.AttributeLists.Count != 0) continue;
                    if (kind == "helper_case") Observe(CaseOf(method.Identifier.ValueText));
                    else if (method.ReturnType is not PredefinedTypeSyntax type || !type.Keyword.IsKind(SyntaxKind.VoidKeyword))
                    {
                        if (method.ExpressionBody != null) Observe("expression");
                        else if (method.Body?.Statements is [ReturnStatementSyntax { Expression: not null }]) Observe("block");
                    }
                }
            }
            else if (kind == "helper_case")
                TreeSitterSymbols.VisitDeclarations(extension, text, (declaration, name, _) =>
                {
                    if (declaration == "function") Observe(CaseOf(name));
                });
            // A mixed style is not a convention, and is never overridden by a saved choice. One example can
            // ground a question, not an automatic recommendation. Two agreeing examples establish the convention.
            if (count == 0 || mixed) return null;
            return new(key, stamp, kind == "helper_case" ? Cases : Bodies, count >= 2 ? first : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or XmlException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static string? CaseOf(string name)
    {
        if (name.Length < 2 || !char.IsAsciiLetter(name[0]) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        if (name.Contains('_')) return name.Any(char.IsAsciiLetterUpper) ? null : "snake_case";
        return char.IsAsciiLetterUpper(name[0]) ? "PascalCase" : name.Any(char.IsAsciiLetterUpper) ? "camelCase" : null;
    }

    private static string? DotNetLibrary(string text)
    {
        if (text.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) || XDocument.Parse(text).Root is not { Name.LocalName: "Project" } root) return null;
        var libraries = new HashSet<string>();
        foreach (var item in root.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
        {
            var library = ((string?)item.Attribute("Include"))?.ToLowerInvariant() switch
            {
                "xunit" or "xunit.v3" => "xunit", "nunit" => "nunit", "mstest" or "mstest.testframework" => "mstest", _ => null
            };
            if (library is null) continue;
            if (item.Parent?.Name.LocalName != "ItemGroup" || item.Parent.Parent != root || item.Attribute("Condition") != null || item.Parent.Attribute("Condition") != null) return null;
            libraries.Add(library);
        }
        return libraries.Count == 1 ? libraries.First() : null;
    }

    private static string? NodeLibrary(string text)
    {
        using var json = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("scripts", out var scripts) || scripts.ValueKind != JsonValueKind.Object
            || !scripts.TryGetProperty("test", out var test) || test.ValueKind != JsonValueKind.String) return null;
        var runner = test.GetString()!.Trim() switch
        {
            "jest" or "jest --runInBand" => "jest", "vitest" or "vitest run" => "vitest", "mocha" => "mocha", _ => null
        };
        if (runner is null) return null;
        var found = false;
        foreach (var section in new[] { "dependencies", "devDependencies" })
        {
            if (!root.TryGetProperty(section, out var packages)) continue;
            if (packages.ValueKind != JsonValueKind.Object) return null;
            foreach (var package in packages.EnumerateObject())
            {
                if (package.Name is not ("jest" or "vitest" or "mocha")) continue;
                if (package.Name != runner || package.Value.ValueKind != JsonValueKind.String || !PackageVersion().IsMatch(package.Value.GetString()!)) return null;
                found = true;
            }
        }
        return found ? runner : null;
    }

    [GeneratedRegex(@"\A[~^]?[0-9]+(?:\.[0-9]+){0,2}\z")]
    private static partial Regex PackageVersion();

    [GeneratedRegex(@"\A(?:[A-Za-z0-9_][A-Za-z0-9_.-]*/)*[A-Za-z0-9_][A-Za-z0-9_.-]*\.(?:cs|[cm]?js|jsx|tsx?|csproj|json)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EvidencePath();
}
