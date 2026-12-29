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
            private sealed record Frame(IMethodSymbol Method, InvocationExpressionSyntax Call, Frame? Parent);

            private IMethodSymbol? Owner(SyntaxNode node)
            {
                var symbol = Model(node).GetEnclosingSymbol(node.SpanStart, cancellation);
                while (symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }) symbol = symbol.ContainingSymbol;
                return symbol as IMethodSymbol;
            }

            private static ExpressionSyntax? Argument(InvocationExpressionSyntax call, IMethodSymbol method, int index) =>
                Argument(call.ArgumentList.Arguments, method, index);

            private static ExpressionSyntax? Argument(SeparatedSyntaxList<ArgumentSyntax> arguments, IMethodSymbol method, int index)
            {
                if (index < 0 || index >= method.Parameters.Length) return null;
                foreach (var argument in arguments)
                    if (argument.NameColon?.Name.Identifier.ValueText == method.Parameters[index].Name) return argument.Expression;
                return index < arguments.Count && arguments[index].NameColon == null ? arguments[index].Expression : null;
            }

            private IEnumerable<Frame?> Contexts(IMethodSymbol? owner, int depth, HashSet<IMethodSymbol>? active = null)
            {
                if (owner == null || depth >= 8 || !calls.TryGetValue(owner.Name, out var invocations)) { yield return null; yield break; }
                var definition = Definition(owner);
                active ??= new(SymbolEqualityComparer.Default);
                if (!active.Add(definition)) { yield return null; yield break; }
                try
                {
                    var count = 0;
                    foreach (var call in invocations)
                    {
                        if (!Spend()) break;
                        if (LocalMethod(call) is not { } method || !Same(Definition(method), definition)) continue;
                        foreach (var outer in Contexts(Owner(call), depth + 1, active))
                        {
                            yield return new Frame(method, call, outer);
                            if (++count >= MaxAlternatives) yield break;
                        }
                    }
                    if (count == 0) yield return null;
                }
                finally { active.Remove(definition); }
            }

            private IMethodSymbol? LocalMethod(InvocationExpressionSyntax call)
            {
                var info = Model(call).GetSymbolInfo(call, cancellation);
                if (info.Symbol is IMethodSymbol method) return Definition(method).DeclaringSyntaxReferences.IsEmpty ? null : method;
                return info.CandidateSymbols.Length == 1 && info.CandidateSymbols[0] is IMethodSymbol candidate
                    && !Definition(candidate).DeclaringSyntaxReferences.IsEmpty ? candidate : null;
            }

            private Value HelperReturn(IMethodSymbol definition, InvocationExpressionSyntax call, IMethodSymbol method, Frame? frame, int depth)
            {
                var declarations = (definition.PartialImplementationPart ?? definition).DeclaringSyntaxReferences;
                if (declarations.Length != 1) return default;
                var declaration = declarations[0].GetSyntax(cancellation);
                var inner = new Frame(method, call, frame);
                return declaration switch
                {
                    MethodDeclarationSyntax member => Returned(member.ExpressionBody, member.Body, inner, depth),
                    LocalFunctionStatementSyntax local => Returned(local.ExpressionBody, local.Body, inner, depth),
                    _ => default
                };
            }

            private Value Returned(ArrowExpressionClauseSyntax? arrow, BlockSyntax? block, Frame? frame, int depth)
            {
                if (arrow != null) return Eval(arrow.Expression, frame, depth);
                if (block == null) return default;
                var result = default(Value);
                var count = 0;
                foreach (var statement in block.DescendantNodes(node => node is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
                    .OfType<ReturnStatementSyntax>())
                {
                    if (statement.Expression == null) continue;
                    if (count == MaxAlternatives) return Unknown(result.Origin);
                    var value = Eval(statement.Expression, frame, depth);
                    result = count++ == 0 ? value : Merge(result, value);
                }
                return result;
            }

            private Value Parameter(IParameterSymbol parameter, Frame? frame, int depth)
            {
                for (var current = frame; current != null; current = current.Parent)
                {
                    if (parameter.ContainingSymbol is not IMethodSymbol owner || !Same(Definition(owner), Definition(current.Method))) continue;
                    var reduced = current.Method.ReducedFrom != null;
                    var ordinal = parameter.Ordinal;
                    var argument = reduced && ordinal == 0 ? Receiver(current.Call) : Argument(current.Call, current.Method, ordinal - (reduced ? 1 : 0));
                    if (argument != null) return Eval(argument, current.Parent, depth);
                    if (parameter.HasExplicitDefaultValue)
                    {
                        if (parameter.ExplicitDefaultValue is string text) return Text(text);
                        if (parameter.ExplicitDefaultValue == null) return new(ValueKind.Null);
                    }
                    return TypedUnknown(parameter.Type, parameter.Name);
                }
                if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ctor)
                {
                    if (ClientType(parameter.Type)) return Client(InjectedBase(ctor.ContainingType, frame, depth));
                    if (OptionsType(parameter.Type) is { } options) return BoundOptions(options, ValueKind.OptionsHandle);
                }
                if (ConfigType(parameter.Type) && !IsType(parameter.Type, Configuration, "IConfigurationSection")) return new(ValueKind.Config, "");
                return TypedUnknown(parameter.Type, parameter.Name);
            }

            private Value TypedUnknown(ITypeSymbol? type, string? origin)
            {
                if (ClientType(type)) return Client();
                return Unknown(origin);
            }

            private Value EvaluateReference(ExpressionSyntax expression, ISymbol? symbol, Frame? frame, int depth)
            {
                Value traced;
                switch (symbol)
                {
                    case ILocalSymbol local:
                        var declaration = local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellation) as VariableDeclaratorSyntax;
                        traced = Reach(expression, local, declaration?.Initializer?.Value, frame, depth);
                        if (traced == default) traced = TypedUnknown(local.Type, local.Name);
                        break;
                    case IParameterSymbol parameter:
                        traced = Reach(expression, parameter, null, frame, depth, Parameter(parameter, frame, depth));
                        break;
                    case IFieldSymbol field:
                        traced = FieldOrProperty(field, field.Type, frame, depth);
                        break;
                    case IPropertySymbol property:
                        traced = FieldOrProperty(property, property.Type, frame, depth);
                        break;
                    default:
                        return TypedUnknown(Type(expression), AssignedName(expression)?.Identifier.ValueText);
                }
                if (traced.Kind == ValueKind.Client && ObjectWrites(expression, symbol, "BaseAddress", traced.Inner ?? default, frame, depth) is { } basis)
                    return Client(basis);
                if (traced.Kind == ValueKind.Request)
                {
                    var method = ObjectWrites(expression, symbol, "Method", new(ValueKind.Verb, traced.Text), frame, depth);
                    var address = ObjectWrites(expression, symbol, "RequestUri", traced.Inner ?? default, frame, depth);
                    if (method.HasValue || address.HasValue)
                        return Request(method is null ? traced.Text : method.Value.Kind == ValueKind.Verb ? method.Value.Text : null,
                            address ?? traced.Inner ?? default);
                }
                return traced;
            }

            private Value FieldOrProperty(ISymbol member, ITypeSymbol type, Frame? frame, int depth)
            {
                if (member.DeclaringSyntaxReferences.Length != 1) return TypedUnknown(type, member.Name);
                var definition = member.DeclaringSyntaxReferences[0].GetSyntax(cancellation);
                if (definition is PropertyDeclarationSyntax property)
                {
                    if (property.ExpressionBody != null) return Eval(property.ExpressionBody.Expression, frame, depth);
                    if (property.AccessorList?.Accessors.FirstOrDefault(accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration)) is { } getter
                        && (getter.Body != null || getter.ExpressionBody != null)) return Returned(getter.ExpressionBody, getter.Body, frame, depth);
                }
                var initializer = definition switch
                {
                    VariableDeclaratorSyntax variable => variable.Initializer?.Value,
                    PropertyDeclarationSyntax auto => auto.Initializer?.Value,
                    _ => null
                };
                var result = initializer == null ? TypedUnknown(type, member.Name) : Eval(initializer, frame, depth);
                if (!assignments.TryGetValue(member.Name, out var writes)) return result;
                var count = 0;
                foreach (var write in writes)
                {
                    if (!Spend()) return Unknown(member.Name);
                    if (write.Parent is InitializerExpressionSyntax || !Same(Symbol(write.Left), member)) continue;
                    if (Owner(write) is not { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } owner
                        || !Same(owner.ContainingType, member.ContainingType) || !write.IsKind(SyntaxKind.SimpleAssignmentExpression)
                        || write.Parent is not ExpressionStatementSyntax { Parent: BlockSyntax { Parent: ConstructorDeclarationSyntax } })
                        return TypedUnknown(type, member.Name);
                    var value = Eval(write.Right, frame, depth);
                    result = count++ == 0 ? value : Merge(result, value);
                }
                return result;
            }

            private Value Reach(ExpressionSyntax read, ISymbol variable, ExpressionSyntax? initializer, Frame? frame, int depth, Value baseline = default)
            {
                if (!assignments.TryGetValue(variable.Name, out var writes))
                    return initializer == null ? baseline : Eval(initializer, frame, depth);
                ExpressionSyntax? latest = initializer;
                var start = initializer?.SpanStart ?? -1;
                var scope = Owner(read);
                foreach (var write in writes)
                {
                    if (!Spend()) return Unknown(variable.Name);
                    if (write.SyntaxTree != read.SyntaxTree || write.SpanStart <= start || write.Span.End >= read.SpanStart) continue;
                    if (!StraightLine(write, read) || !Same(Symbol(write.Left), variable) || !Same(Owner(write), scope)) continue;
                    if (!write.IsKind(SyntaxKind.SimpleAssignmentExpression)) continue;
                    latest = write.Right;
                    start = write.SpanStart;
                }
                var result = latest == null ? baseline : Eval(latest, frame, depth);
                foreach (var write in writes)
                {
                    if (!Spend()) return Unknown(variable.Name);
                    if (write.SyntaxTree != read.SyntaxTree || write.SpanStart <= start || write == latest?.Parent) continue;
                    if (write.Span.End >= read.SpanStart && !Repeated(write, read)) continue;
                    if (!Same(Symbol(write.Left), variable)) continue;
                    if (!write.IsKind(SyntaxKind.SimpleAssignmentExpression)) return Unknown(result.Origin ?? variable.Name);
                    result = Merge(result, Eval(write.Right, frame, depth));
                }
                return result;
            }

            private Value? ObjectWrites(ExpressionSyntax read, ISymbol variable, string member, Value baseline, Frame? frame, int depth)
            {
                if (!assignments.TryGetValue(member, out var writes)) return null;
                var start = -1;
                ExpressionSyntax? latest = null;
                var scope = Owner(read);
                bool Matches(AssignmentExpressionSyntax write) => write.Left is MemberAccessExpressionSyntax access
                    && Same(Symbol(access.Expression), variable);
                foreach (var write in writes)
                {
                    if (!Spend()) return Unknown(variable.Name);
                    if (write.SyntaxTree != read.SyntaxTree || write.SpanStart <= start || write.Span.End >= read.SpanStart) continue;
                    if (!StraightLine(write, read) || !Matches(write)) continue;
                    if (!write.IsKind(SyntaxKind.SimpleAssignmentExpression)) continue;
                    latest = write.Right;
                    start = write.SpanStart;
                }
                Value? constructed = null;
                Value? result = latest == null ? null : Eval(latest, frame, depth);
                foreach (var write in writes)
                {
                    if (!Spend()) return Unknown(variable.Name);
                    if (write == latest?.Parent || !Matches(write)) continue;
                    if (!write.IsKind(SyntaxKind.SimpleAssignmentExpression)) return Unknown(baseline.Origin ?? variable.Name);
                    var owner = Owner(write);
                    if (write.SyntaxTree != read.SyntaxTree || !Same(owner, scope))
                    {
                        if (variable is not (IFieldSymbol or IPropertySymbol)
                            || owner is not { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor }
                            || !Same(owner.ContainingType, variable.ContainingType)
                            || write.Parent is not ExpressionStatementSyntax { Parent: BlockSyntax { Parent: ConstructorDeclarationSyntax } })
                            return Unknown(baseline.Origin ?? variable.Name);
                        var value = Eval(write.Right, frame, depth);
                        constructed = constructed.HasValue ? Merge(constructed.Value, value) : value;
                        continue;
                    }
                    if (write.SpanStart <= start || write.Span.End >= read.SpanStart && !Repeated(write, read)) continue;
                    result = Merge(result ?? constructed ?? baseline, Eval(write.Right, frame, depth));
                }
                return result ?? constructed;
            }

            private static bool StraightLine(AssignmentExpressionSyntax write, SyntaxNode read) =>
                write.Parent is ExpressionStatementSyntax { Parent: BlockSyntax block } && read.Ancestors().Contains(block);

            private static bool Repeated(SyntaxNode write, SyntaxNode read) => read.Ancestors().Any(node =>
                node is (ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax) && node.Span.Contains(write.Span));
        }
    }
}