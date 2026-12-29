using System.Reflection;
using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private void ScanCSharpHttp(IReadOnlyList<(string File, string Text)> files)
        {
            if (files.Count != 0) new CSharpHttp(this, ct).Run(files);
        }

        private sealed partial class CSharpHttp
        {
            private readonly Scan scan;
            private readonly CancellationToken cancellation;

            public CSharpHttp(Scan scan, CancellationToken cancellation)
            {
                this.scan = scan;
                this.cancellation = cancellation;
            }

            private const int MaxDepth = 40;
            private const int MaxAlternatives = 32;
            private const int MaxText = 2048;
            private const string Http = "System.Net.Http";
            private const string HttpJson = "System.Net.Http.Json";
            private const string Configuration = "Microsoft.Extensions.Configuration";
            private const string Options = "Microsoft.Extensions.Options";
            private const string DependencyInjection = "Microsoft.Extensions.DependencyInjection";

            private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);
            // Only the scanner's own framework types. Never load target assemblies or resolve project/package references.
            private static readonly Lazy<MetadataReference[]> References = new(RuntimeReferences);

            private static unsafe MetadataReference[] RuntimeReferences()
            {
                var assemblies = new HashSet<Assembly>
                {
                    typeof(object).Assembly,
                    typeof(Uri).Assembly,
                    typeof(System.Net.Http.HttpClient).Assembly,
                    typeof(System.Net.Http.IHttpClientFactory).Assembly,
                    typeof(System.Net.Http.Json.HttpClientJsonExtensions).Assembly,
                    typeof(System.Text.Json.JsonSerializer).Assembly,
                    typeof(Microsoft.Extensions.Configuration.IConfiguration).Assembly,
                    typeof(Microsoft.Extensions.Configuration.ConfigurationBinder).Assembly,
                    typeof(Microsoft.Extensions.Configuration.ConfigurationManager).Assembly,
                    typeof(Microsoft.Extensions.Options.IOptions<>).Assembly,
                    typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly,
                    typeof(Microsoft.Extensions.DependencyInjection.OptionsConfigurationServiceCollectionExtensions).Assembly,
                    typeof(Microsoft.Extensions.Hosting.IHost).Assembly,
                    typeof(Microsoft.Extensions.Logging.ILogger).Assembly,
                    typeof(Microsoft.AspNetCore.Builder.WebApplication).Assembly
                };
                // Framework facades can be bundled; raw metadata is accessible without assembly paths.
                foreach (var name in new[] { "System.Runtime", "System.Collections", "System.Threading.Tasks", "System.Net.Primitives" })
                    assemblies.Add(System.Reflection.Assembly.Load(name));
                var references = new List<MetadataReference>(assemblies.Count);
                foreach (var assembly in assemblies)
                    if (assembly.TryGetRawMetadata(out var metadata, out var size))
                        references.Add(AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((nint)metadata, size)).GetReference());
                return references.ToArray();
            }
            private static readonly SyntaxTree ImplicitUsings = CSharpSyntaxTree.ParseText("""
                global using System;
                global using System.Collections.Generic;
                global using System.Linq;
                global using System.Net.Http;
                global using System.Threading;
                global using System.Threading.Tasks;
                global using Microsoft.AspNetCore.Builder;
                global using Microsoft.Extensions.Configuration;
                global using Microsoft.Extensions.DependencyInjection;
                """, ParseOptions);

            private readonly Dictionary<SyntaxTree, SemanticModel> models = [];
            private readonly Dictionary<string, List<InvocationExpressionSyntax>> calls = new(StringComparer.Ordinal);
            private readonly Dictionary<string, List<AssignmentExpressionSyntax>> assignments = new(StringComparer.Ordinal);
            private int remaining = 160_000;

            public void Run(IReadOnlyList<(string File, string Text)> files)
            {
                if (!files.Any(file => Relevant(file.Text))) return;
                var trees = new List<SyntaxTree>();
                var chars = 12_000_000;
                foreach (var (file, text) in files.OrderByDescending(file => Relevant(file.Text)))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (trees.Count == 2400 || text.Length > chars) { scan.Partial = true; continue; }
                    chars -= text.Length;
                    trees.Add(CSharpSyntaxTree.ParseText(text, ParseOptions, file, cancellationToken: cancellation));
                }
                var compilation = CSharpCompilation.Create("AIT.HttpDiscovery", trees.Append(ImplicitUsings), References.Value,
                    new CSharpCompilationOptions(OutputKind.ConsoleApplication));
                foreach (var tree in trees)
                {
                    cancellation.ThrowIfCancellationRequested();
                    models[tree] = compilation.GetSemanticModel(tree);
                    foreach (var node in tree.GetRoot(cancellation).DescendantNodes())
                    {
                        if (node is InvocationExpressionSyntax call && CalledName(call) is { } name)
                            Add(calls, name.Identifier.ValueText, call);
                        else if (node is AssignmentExpressionSyntax write && AssignedName(write.Left) is { } member)
                            Add(assignments, member.Identifier.ValueText, write);
                    }
                }
                FindBindings();
                foreach (var (name, invocations) in calls)
                {
                    if (!IsRequestSend(name) && VerbFor(name) == null) continue;
                    foreach (var invocation in invocations)
                    {
                        if (!Spend()) return;
                        ScanSend(invocation, name);
                    }
                }
            }

            private static bool Relevant(string text) => text.Contains("HttpClient", StringComparison.Ordinal)
                || text.Contains("HttpRequestMessage", StringComparison.Ordinal);

            private bool Spend()
            {
                if ((remaining & 127) == 0) cancellation.ThrowIfCancellationRequested();
                if (remaining <= 0) { scan.Partial = true; return false; }
                remaining--;
                return true;
            }

            private SemanticModel Model(SyntaxNode node) => models[node.SyntaxTree];
            private ISymbol? Symbol(SyntaxNode node) => Model(node).GetSymbolInfo(node, cancellation).Symbol;
            private ITypeSymbol? Type(ExpressionSyntax expression) => Model(expression).GetTypeInfo(expression, cancellation).Type;
            private static bool Same(ISymbol? a, ISymbol? b) => a != null && SymbolEqualityComparer.Default.Equals(a, b);
            private static bool IsType(ITypeSymbol? type, string ns, string name) => type is INamedTypeSymbol named
                && named.Arity == 0 && Framework(named, ns, name);
            private static bool Framework(INamedTypeSymbol? type, string ns, string name) => type is not null
                && type.TypeKind != TypeKind.Error && type.Name == name && type.DeclaringSyntaxReferences.IsEmpty
                && type.ContainingNamespace.ToDisplayString() == ns;
            private static bool ConfigType(ITypeSymbol? type) => IsType(type, Configuration, "IConfiguration")
                || IsType(type, Configuration, "IConfigurationSection") || IsType(type, Configuration, "ConfigurationManager")
                || IsType(type, Configuration, "IConfigurationRoot");
            private static bool ClientType(ITypeSymbol? type) => IsType(type, Http, "HttpClient");
            private static bool RequestType(ITypeSymbol? type) => IsType(type, Http, "HttpRequestMessage");

            private static void Add<T>(Dictionary<string, List<T>> index, string key, T item)
            {
                if (!index.TryGetValue(key, out var list)) index[key] = list = [];
                list.Add(item);
            }

            private static SimpleNameSyntax? CalledName(InvocationExpressionSyntax call) => call.Expression switch
            {
                SimpleNameSyntax name => name,
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                _ => null
            };

            private static SimpleNameSyntax? AssignedName(ExpressionSyntax expression) => expression switch
            {
                SimpleNameSyntax name => name,
                MemberAccessExpressionSyntax access => access.Name,
                _ => null
            };

            private static ExpressionSyntax? Receiver(InvocationExpressionSyntax call) => call.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Expression,
                MemberBindingExpressionSyntax => call.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression,
                _ => null
            };

            private static string? VerbFor(string name) => name switch
            {
                "GetAsync" or "GetStringAsync" or "GetStreamAsync" or "GetByteArrayAsync"
                    or "GetFromJsonAsync" or "GetFromJsonAsAsyncEnumerable" => "GET",
                "PostAsync" or "PostAsJsonAsync" => "POST",
                "PutAsync" or "PutAsJsonAsync" => "PUT",
                "PatchAsync" or "PatchAsJsonAsync" => "PATCH",
                "DeleteAsync" or "DeleteFromJsonAsync" => "DELETE",
                _ => null
            };

            private static bool IsRequestSend(string name) => name is "SendAsync" or "Send";
            private static IMethodSymbol Definition(IMethodSymbol method) => (method.ReducedFrom ?? method).OriginalDefinition;
            private static bool IsSend(IMethodSymbol method) => Framework(method.ContainingType, Http, "HttpClient")
                || Framework(method.ContainingType, HttpJson, "HttpClientJsonExtensions");

            private IMethodSymbol? SendMethod(InvocationExpressionSyntax call)
            {
                var info = Model(call).GetSymbolInfo(call, cancellation);
                if (info.Symbol is IMethodSymbol bound) return IsSend(bound) ? bound : null;
                // A missing target reference can prevent an overload from binding. Accept only unanimous
                // framework candidates, not similarly named source methods, caches or dynamic receivers.
                IMethodSymbol? method = null;
                foreach (var candidate in info.CandidateSymbols)
                {
                    if (candidate is not IMethodSymbol possible || !IsSend(possible)) return null;
                    method = possible;
                }
                return method;
            }

            private void ScanSend(InvocationExpressionSyntax call, string name)
            {
                if (SendMethod(call) is not { } method) return;
                var client = method.IsExtensionMethod && method.ReducedFrom == null
                    ? Argument(call, method, 0) : Receiver(call);
                var argument = Argument(call, method, method.IsExtensionMethod && method.ReducedFrom == null ? 1 : 0);
                if (argument == null) return;
                var position = call.SyntaxTree.GetLineSpan(call.Span, cancellation).StartLinePosition.Line + 1;
                var seen = new HashSet<(string? Verb, string? Target, string? Origin)>();
                foreach (var frame in Contexts(Owner(call), 0).Take(MaxAlternatives))
                {
                    if (!Spend()) return;
                    var destination = Eval(argument, frame, 0);
                    var verb = VerbFor(name);
                    if (IsRequestSend(name))
                    {
                        if (destination.Kind != ValueKind.Request)
                        {
                            if (RequestType(Type(argument)) && seen.Add((null, null, destination.Origin)))
                                scan.RecordHttp(call.SyntaxTree.FilePath, position, null, null, destination.Origin);
                            continue;
                        }
                        verb = destination.Text;
                        destination = destination.Inner ?? default;
                    }
                    if (verb == null) destination = Unknown(destination.Origin);
                    if (destination.Kind is (ValueKind.Text or ValueKind.Null) && (destination.Text == null || !HttpAbsolute(destination.Text)))
                    {
                        var basis = client is null ? default : Eval(client, frame, 0).Inner ?? default;
                        if (basis.Kind == ValueKind.Text)
                            destination = destination.Kind == ValueKind.Null ? basis : CombineUri(basis, destination);
                        else if (basis.Origin != null) destination = Unknown(basis.Origin);
                    }
                    var target = destination.Kind == ValueKind.Text && IsTraceable(destination.Text!) ? destination.Text : null;
                    if (seen.Add((verb, target, destination.Origin)))
                        scan.RecordHttp(call.SyntaxTree.FilePath, position, verb, target, destination.Origin);
                }
            }
        }
    }
}