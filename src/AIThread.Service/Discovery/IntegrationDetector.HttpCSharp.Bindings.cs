using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private sealed partial class CSharpHttp
        {
            private sealed record OptionBinding(string Key, string File);
            private readonly Dictionary<INamedTypeSymbol, OptionBinding?> optionBindings = new(SymbolEqualityComparer.Default);
            private readonly Dictionary<INamedTypeSymbol, List<string>> typedClients = new(SymbolEqualityComparer.Default);
            private readonly Dictionary<string, List<ExpressionSyntax?>> clientBases = new(StringComparer.Ordinal);

            private void FindBindings()
            {
                foreach (var name in new[] { "Configure", "Bind", "BindConfiguration" })
                {
                    if (!calls.TryGetValue(name, out var bindings)) continue;
                    foreach (var call in bindings)
                    {
                        if (!Spend()) return;
                        if (Symbol(call) is not IMethodSymbol method) continue;
                        var owner = Definition(method).ContainingType;
                        INamedTypeSymbol? options;
                        ExpressionSyntax? key;
                        bool section;
                        if (name == "Configure" && Framework(owner, DependencyInjection, "OptionsConfigurationServiceCollectionExtensions"))
                        {
                            options = method.TypeArguments.FirstOrDefault() as INamedTypeSymbol;
                            key = ConfigArgument(call, method);
                            section = true;
                        }
                        else if (name is "Bind" or "BindConfiguration" && Framework(owner, DependencyInjection, "OptionsBuilderConfigurationExtensions"))
                        {
                            options = OptionsType(Definition(method).Parameters.FirstOrDefault()?.Type, "OptionsBuilder");
                            var builder = method.ReducedFrom != null ? Receiver(call) : Argument(call, method, 0);
                            if (builder != null) options = OptionsType(Type(builder), "OptionsBuilder");
                            section = name == "Bind";
                            key = section ? ConfigArgument(call, method) : Argument(call, method, method.ReducedFrom != null ? 0 : 1);
                        }
                        else continue;
                        if (options == null || key == null || options.DeclaringSyntaxReferences.IsEmpty) continue;
                        // IOptions.Value reads the unnamed instance, not named Configure registrations.
                        if (name == "Configure" && method.Parameters.FirstOrDefault(parameter => parameter.Name == "name") is { } named
                            && (Argument(call, method, named.Ordinal) is not { } selected || Eval(selected, null, 0).Text != "")) continue;
                        var value = Eval(key, null, 0);
                        var path = (section ? value.Kind == ValueKind.Config : value.Kind == ValueKind.Text) ? value.Text : null;
                        var binding = path != null ? new OptionBinding(path, call.SyntaxTree.FilePath) : null;
                        if (optionBindings.TryGetValue(options, out var previous) && previous != binding) binding = null;
                        optionBindings[options] = binding;
                    }
                }

                foreach (var name in new[] { "AddHttpClient", "ConfigureHttpClient", "AddTypedClient" })
                {
                    if (!calls.TryGetValue(name, out var registrations)) continue;
                    foreach (var call in registrations)
                    {
                        if (!Spend()) return;
                        if (Symbol(call) is not IMethodSymbol method || !Registration(method, name)) continue;
                        var client = RegistrationName(call, 0);
                        if (client == null) continue;
                        if (name is "AddHttpClient" or "AddTypedClient" && method.TypeArguments.LastOrDefault() is INamedTypeSymbol type)
                        {
                            if (!typedClients.TryGetValue(type, out var names)) typedClients[type] = names = [];
                            if (!names.Contains(client, StringComparer.Ordinal)) names.Add(client);
                        }
                        foreach (var argument in call.ArgumentList.Arguments)
                        {
                            if (argument.Expression is not AnonymousFunctionExpressionSyntax lambda) continue;
                            foreach (var write in lambda.Body.DescendantNodesAndSelf(node => node == lambda.Body
                                || node is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax).OfType<AssignmentExpressionSyntax>())
                            {
                                if (!Spend()) return;
                                if (write.Left is not MemberAccessExpressionSyntax access || access.Name.Identifier.ValueText != "BaseAddress"
                                    || Symbol(access) is not IPropertySymbol property || !ClientType(property.ContainingType)
                                    || Symbol(access.Expression) is not IParameterSymbol parameter
                                    || !lambda.Span.Contains(parameter.DeclaringSyntaxReferences.FirstOrDefault()?.Span ?? default)) continue;
                                // A conditional override is not a proven base, even when its value is a literal.
                                var definite = write.IsKind(SyntaxKind.SimpleAssignmentExpression) && (write == lambda.Body
                                    || write.Parent is ExpressionStatementSyntax && write.Parent.Parent == lambda.Body);
                                Add(clientBases, client, definite ? write.Right : null);
                            }
                        }
                    }
                }
            }

            private static bool Registration(IMethodSymbol method, string name) => name == "AddHttpClient"
                ? Framework(Definition(method).ContainingType, DependencyInjection, "HttpClientFactoryServiceCollectionExtensions")
                : Framework(Definition(method).ContainingType, DependencyInjection, "HttpClientBuilderExtensions");

            private string? RegistrationName(ExpressionSyntax expression, int depth)
            {
                if (depth >= 8 || !Spend()) return null;
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax wrapper: return RegistrationName(wrapper.Expression, depth + 1);
                    case InvocationExpressionSyntax call when Symbol(call) is IMethodSymbol method:
                        var name = method.Name;
                        if (name == "AddHttpClient" && Registration(method, name))
                        {
                            foreach (var parameter in method.Parameters)
                            {
                                if (parameter.Name != "name" || parameter.Type.SpecialType != SpecialType.System_String) continue;
                                if (Argument(call, method, parameter.Ordinal) is not { } argument) return null;
                                var value = Eval(argument, null, depth + 1);
                                return value.Kind == ValueKind.Text && !value.Text!.Contains(Hole, StringComparison.Ordinal) ? value.Text : null;
                            }
                            return method.TypeArguments.FirstOrDefault()?.Name ?? "";
                        }
                        if ((name is "ConfigureHttpClient" or "AddTypedClient" && Registration(method, name))
                            || Framework(Definition(method).ContainingType, DependencyInjection, "HttpClientBuilderExtensions"))
                        {
                            var builder = method.ReducedFrom != null ? Receiver(call) : Argument(call, method, 0);
                            return builder == null ? null : RegistrationName(builder, depth + 1);
                        }
                        return null;
                    case SimpleNameSyntax when Symbol(expression) is ILocalSymbol local
                        && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellation) is VariableDeclaratorSyntax { Initializer.Value: { } value }:
                        return assignments.ContainsKey(local.Name) ? null : RegistrationName(value, depth + 1);
                    default: return null;
                }
            }

            private ExpressionSyntax? ConfigArgument(InvocationExpressionSyntax call, IMethodSymbol method)
            {
                foreach (var parameter in method.Parameters)
                    if (ConfigType(parameter.Type)) return Argument(call, method, parameter.Ordinal);
                return null;
            }

            private Value ClientBase(string name, Frame? frame, int depth)
            {
                if (!clientBases.TryGetValue(name, out var values)) return default;
                if (values.Count > MaxAlternatives) return Unknown("IHttpClientFactory.CreateClient");
                var result = Evaluate(values[0]);
                for (var i = 1; i < values.Count; i++) result = Merge(result, Evaluate(values[i]));
                Value Evaluate(ExpressionSyntax? value) => value == null ? Unknown("BaseAddress") : Eval(value, frame, depth);
                return result;
            }

            private Value InjectedBase(INamedTypeSymbol type, Frame? frame, int depth)
            {
                if (!typedClients.TryGetValue(type, out var names)) return ClientBase("", frame, depth);
                if (names.Count > MaxAlternatives) return Unknown(type.Name);
                var result = ClientBase(names[0], frame, depth);
                for (var i = 1; i < names.Count; i++) result = Merge(result, ClientBase(names[i], frame, depth));
                return result;
            }

            private static INamedTypeSymbol? OptionsType(ITypeSymbol? type, string? expected = null)
            {
                if (type is not INamedTypeSymbol { Arity: 1 } named || named.TypeArguments[0] is not INamedTypeSymbol options) return null;
                if (expected != null) return Framework(named, Options, expected) ? options : null;
                return (named.Name is "IOptions" or "IOptionsSnapshot" or "IOptionsMonitor") && Framework(named, Options, named.Name) ? options : null;
            }

            private Value BoundOptions(INamedTypeSymbol options, ValueKind kind) => optionBindings.TryGetValue(options, out var binding) && binding != null
                ? new(kind, binding.Key, Data: new(default, File: binding.File)) : Unknown(options.Name);

            private Value ConfigLookup(ExpressionSyntax config, ExpressionSyntax key, Frame? frame, int depth)
            {
                var path = ConfigKey(config, key, frame, depth);
                return path.Kind == ValueKind.Text ? ConfigValue(config, path.Text!) : path;
            }

            private Value ConfigKey(ExpressionSyntax config, ExpressionSyntax key, Frame? frame, int depth)
            {
                if (!ConfigType(Type(config))) return default;
                var root = Eval(config, frame, depth);
                var name = Eval(key, frame, depth);
                if (name.Kind != ValueKind.Text || name.Text!.Contains(Hole, StringComparison.Ordinal)) return Unknown(root.Origin ?? name.Origin);
                if (root.Kind != ValueKind.Config) return Unknown(root.Origin ?? name.Origin);
                return Text(string.IsNullOrEmpty(root.Text) ? name.Text : root.Text + ":" + name.Text);
            }

            private Value ConfigValue(SyntaxNode source, string key, string? bindingFile = null)
            {
                if (key.Length is < 1 or > 160 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ':' or '.')) return default;
                var value = scan.HttpSetting(bindingFile ?? source.SyntaxTree.FilePath, key);
                return value == null ? Unknown(key) : Text(value, key);
            }
        }
    }
}