using System.Text;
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
            private const string Hole = "{value}";
            private enum ValueKind { Unknown, Null, Text, Verb, Request, Client, Config, OptionsHandle, BoundOptions, Record }
            private readonly record struct Value(ValueKind Kind, string? Text = null, string? Origin = null, Payload? Data = null)
            {
                public Value? Inner => Data?.Inner;
            }
            private sealed record Payload(Value Inner, BaseObjectCreationExpressionSyntax? Object = null, Frame? Frame = null, string? File = null);
            private static Value Unknown(string? origin) => new(ValueKind.Unknown, Origin: origin);
            private static Value Text(string text, string? origin = null) => text.Length <= MaxText
                ? new(ValueKind.Text, text, origin) : Unknown(origin);
            private static Value Client(Value basis = default) => new(ValueKind.Client, Data: basis == default ? null : new(basis));
            private static Value Request(string? method, Value target) => new(ValueKind.Request, method, target.Origin, new(target));
            private static bool HttpAbsolute(string value) => value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            private static bool IsTraceable(string value)
            {
                if (HttpAbsolute(value))
                {
                    var authority = value.AsSpan(value.IndexOf(':') + 3);
                    var end = authority.IndexOfAny("/\\?#");
                    if ((end < 0 ? authority : authority[..end]).IndexOfAny("{}$@") >= 0) return false;
                    // Reject URLs whose entire path starts with an unknown value; a known query shape is not a route.
                    return end < 0 || authority[end] != '/' || !authority[(end + 1)..].StartsWith(Hole, StringComparison.Ordinal);
                }
                return !value.StartsWith("//", StringComparison.Ordinal) && !value.Contains('\\')
                    && !value.AsSpan(value.StartsWith('/') ? 1 : 0).StartsWith(Hole, StringComparison.Ordinal);
            }

            private static Value CombineUri(Value basis, Value address)
            {
                var origin = basis.Origin ?? address.Origin;
                if (basis.Kind != ValueKind.Text || address.Kind != ValueKind.Text || !IsTraceable(basis.Text!) || !IsTraceable(address.Text!)
                    || !HttpAbsolute(basis.Text!) || !Uri.TryCreate(basis.Text, UriKind.Absolute, out var uri)) return Unknown(origin);
                return Uri.TryCreate(uri, address.Text, out var result)
                    ? Text(result.AbsoluteUri.Replace("%7Bvalue%7D", Hole, StringComparison.OrdinalIgnoreCase), origin) : Unknown(origin);
            }

            private static Value Merge(Value a, Value b)
            {
                if (a == b) return a;
                var origin = a.Origin ?? b.Origin;
                if (a.Kind == ValueKind.Text && b.Kind == ValueKind.Text && a.Text == b.Text) return Text(a.Text!, origin);
                if (a.Kind == ValueKind.Client && b.Kind == ValueKind.Client) return Client(Merge(a.Inner ?? default, b.Inner ?? default));
                if (a.Kind == ValueKind.Request && b.Kind == ValueKind.Request && a.Text == b.Text)
                    return Request(a.Text, Merge(a.Inner ?? default, b.Inner ?? default));
                return Unknown(origin);
            }

            private Value Eval(ExpressionSyntax expression, Frame? frame, int depth)
            {
                if (depth >= MaxDepth || !Spend()) return default;
                var constant = Model(expression).GetConstantValue(expression, cancellation);
                if (constant.HasValue && constant.Value is string text) return Text(text);
                if (constant.HasValue && constant.Value is null) return new(ValueKind.Null);
                var next = depth + 1;
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax wrapped: return Eval(wrapped.Expression, frame, next);
                    case CastExpressionSyntax cast: return Eval(cast.Expression, frame, next);
                    case AwaitExpressionSyntax awaited: return Eval(awaited.Expression, frame, next);
                    case PostfixUnaryExpressionSyntax suppress when suppress.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                        return Eval(suppress.Operand, frame, next);
                    case ConditionalExpressionSyntax branch:
                        var condition = Model(branch.Condition).GetConstantValue(branch.Condition, cancellation);
                        return condition.HasValue && condition.Value is bool choose
                            ? Eval(choose ? branch.WhenTrue : branch.WhenFalse, frame, next)
                            : Merge(Eval(branch.WhenTrue, frame, next), Eval(branch.WhenFalse, frame, next));
                    case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression):
                        var left = Eval(binary.Left, frame, next);
                        if (binary.Right is ThrowExpressionSyntax || left.Kind is ValueKind.Text or ValueKind.OptionsHandle or ValueKind.BoundOptions
                            or ValueKind.Config or ValueKind.Request) return left;
                        var right = Eval(binary.Right, frame, next);
                        return left.Kind == ValueKind.Null ? right : Merge(left, right);
                    case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression) && Type(binary)?.SpecialType == SpecialType.System_String:
                        return Join(Eval(binary.Left, frame, next), Eval(binary.Right, frame, next));
                    case InterpolatedStringExpressionSyntax interpolation: return Interpolate(interpolation, frame, next);
                    case BaseObjectCreationExpressionSyntax creation: return Create(creation, frame, next);
                    case ConditionalAccessExpressionSyntax conditional: return Eval(conditional.WhenNotNull, frame, next);
                    case ElementAccessExpressionSyntax index when index.ArgumentList.Arguments.Count == 1:
                        return ConfigLookup(index.Expression, index.ArgumentList.Arguments[0].Expression, frame, next);
                    case ElementBindingExpressionSyntax index when index.ArgumentList.Arguments.Count == 1
                        && index.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault() is { } conditional:
                        return ConfigLookup(conditional.Expression, index.ArgumentList.Arguments[0].Expression, frame, next);
                    case InvocationExpressionSyntax call: return EvaluateCall(call, frame, next);
                    case MemberAccessExpressionSyntax member: return EvaluateMember(member, member.Expression, frame, next);
                    case MemberBindingExpressionSyntax binding when binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                        .FirstOrDefault() is { } conditional:
                        return EvaluateMember(binding, conditional.Expression, frame, next);
                    case SimpleNameSyntax: return EvaluateReference(expression, Symbol(expression), frame, next);
                    default: return default;
                }
            }

            private static Value Join(Value a, Value b) => a.Kind != ValueKind.Text && b.Kind != ValueKind.Text
                ? Unknown(a.Origin ?? b.Origin) : Text(Part(a) + Part(b), a.Origin ?? b.Origin);

            private static string Part(Value value) => value.Kind switch { ValueKind.Text => value.Text!, ValueKind.Null => "", _ => Hole };

            private Value Interpolate(InterpolatedStringExpressionSyntax interpolation, Frame? frame, int depth)
            {
                var builder = new StringBuilder();
                string? origin = null;
                foreach (var item in interpolation.Contents)
                {
                    if (item is InterpolatedStringTextSyntax literal) builder.Append(literal.TextToken.ValueText);
                    else if (item is InterpolationSyntax piece)
                    {
                        var value = Eval(piece.Expression, frame, depth);
                        if (piece.AlignmentClause != null || piece.FormatClause != null) value = Unknown(value.Origin);
                        else if (value.Kind == ValueKind.Unknown)
                        {
                            var constant = Model(piece.Expression).GetConstantValue(piece.Expression, cancellation);
                            if (constant.HasValue && constant.Value is IFormattable formatted)
                                value = Text(formatted.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
                        }
                        builder.Append(Part(value));
                        origin ??= value.Origin;
                    }
                    if (builder.Length > MaxText) return Unknown(origin);
                }
                return Text(builder.ToString(), origin);
            }

            private Value Create(BaseObjectCreationExpressionSyntax creation, Frame? frame, int depth)
            {
                var type = Type(creation);
                var ctor = Symbol(creation) as IMethodSymbol;
                var arguments = creation.ArgumentList?.Arguments ?? default;
                ExpressionSyntax? At(int index) => ctor != null ? Argument(arguments, ctor, index)
                    : index < arguments.Count && arguments[index].NameColon == null ? arguments[index].Expression : null;
                ExpressionSyntax? Initialize(string member) => creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>()
                    .LastOrDefault(write => AssignedName(write.Left)?.Identifier.ValueText == member)?.Right;
                if (ClientType(type)) return Client(Initialize("BaseAddress") is { } basis ? Eval(basis, frame, depth) : default);
                if (RequestType(type))
                {
                    var method = (Initialize("Method") ?? At(0)) is { } verb ? Eval(verb, frame, depth)
                        : arguments.Count == 0 ? new(ValueKind.Verb, "GET") : default;
                    var address = (Initialize("RequestUri") ?? At(1)) is { } uri ? Eval(uri, frame, depth)
                        : arguments.Count == 0 ? new(ValueKind.Null) : default;
                    return Request(method.Kind == ValueKind.Verb ? method.Text : null, address);
                }
                if (IsType(type, "System", "Uri") && At(0) is { } first)
                {
                    var left = Eval(first, frame, depth);
                    if (At(1) is not { } second) return left;
                    if (ctor?.Parameters[1].Name != "uriKind") return CombineUri(left, Eval(second, frame, depth));
                    var kind = Model(second).GetConstantValue(second, cancellation);
                    return left.Kind == ValueKind.Text && kind.HasValue && kind.Value is int mode
                        && (mode is < 0 or > 2 || !Uri.TryCreate(left.Text, (UriKind)mode, out _)) ? Unknown(left.Origin) : left;
                }
                if (IsType(type, Http, "HttpMethod") && At(0) is { } argument)
                {
                    var verb = Eval(argument, frame, depth);
                    return verb.Kind == ValueKind.Text ? HttpVerb(verb.Text!) : Unknown(verb.Origin);
                }
                return type is INamedTypeSymbol { IsRecord: true } ? new(ValueKind.Record, Data: new(default, creation, frame)) : Unknown(type?.Name);
            }

            private static Value HttpVerb(string verb) => verb.Length is > 0 and <= 20 && verb.All(c => char.IsAsciiLetter(c) || c == '-')
                ? new(ValueKind.Verb, verb.ToUpperInvariant()) : default;

            private Value EvaluateMember(ExpressionSyntax member, ExpressionSyntax receiver, Frame? frame, int depth)
            {
                var symbol = Symbol(member);
                if (symbol == null && member is MemberBindingExpressionSyntax binding) symbol = Symbol(binding.Name);
                if (symbol is IFieldSymbol { Name: "Empty", IsStatic: true, ContainingType.SpecialType: SpecialType.System_String }) return Text("");
                if (symbol is IPropertySymbol property)
                {
                    if (IsType(property.ContainingType, Http, "HttpMethod") && property.IsStatic) return HttpVerb(property.Name);
                    if (ClientType(property.ContainingType) && property.Name == "BaseAddress")
                        return Eval(receiver, frame, depth).Inner ?? Unknown("BaseAddress");
                    if (RequestType(property.ContainingType) && property.Name is "Method" or "RequestUri")
                    {
                        var request = Eval(receiver, frame, depth);
                        if (request.Kind != ValueKind.Request) return Unknown(request.Origin);
                        return property.Name == "Method" ? new(ValueKind.Verb, request.Text, request.Origin) : request.Inner ?? default;
                    }
                    if (OptionsType(property.ContainingType) is not null && property.Name is "Value" or "CurrentValue")
                    {
                        var options = Eval(receiver, frame, depth);
                        return options.Kind == ValueKind.OptionsHandle ? options with { Kind = ValueKind.BoundOptions } : Unknown(options.Origin);
                    }
                    if (property.Name == "Value" && IsType(property.ContainingType, Configuration, "IConfigurationSection"))
                    {
                        var section = Eval(receiver, frame, depth);
                        return section.Kind == ValueKind.Config && !string.IsNullOrEmpty(section.Text)
                            ? ConfigValue(member, section.Text) : Unknown(section.Origin);
                    }
                    if (IsType(property.ContainingType, "System", "Uri") && property.Name is "OriginalString" or "AbsoluteUri")
                        return Eval(receiver, frame, depth);
                    if (ConfigType(property.Type) &&
                        (Framework(property.ContainingType, "Microsoft.AspNetCore.Builder", "WebApplicationBuilder")
                            || Framework(property.ContainingType, "Microsoft.Extensions.Hosting", "HostApplicationBuilder")
                            || Framework(property.ContainingType, "Microsoft.AspNetCore.Hosting", "WebHostBuilderContext")
                            || Framework(property.ContainingType, "Microsoft.Extensions.Hosting", "HostBuilderContext")))
                        return new(ValueKind.Config, "");
                    if (receiver is not ThisExpressionSyntax and not BaseExpressionSyntax && !property.IsStatic)
                    {
                        var container = Eval(receiver, frame, depth);
                        if (container.Kind == ValueKind.BoundOptions)
                        {
                            var key = string.IsNullOrEmpty(container.Text) ? property.Name : container.Text + ":" + property.Name;
                            if (property.Type.SpecialType == SpecialType.System_String || IsType(property.Type, "System", "Uri"))
                                return property.SetMethod != null ? ConfigValue(member, key, container.Data?.File) : Unknown(property.Name);
                            if (!property.DeclaringSyntaxReferences.IsEmpty) return container with { Text = key };
                        }
                        if (container.Kind == ValueKind.Record) return RecordProperty(container, property, depth);
                        if (container.Origin != null && !property.DeclaringSyntaxReferences.IsEmpty) return Unknown(container.Origin);
                    }
                }
                return EvaluateReference(member, symbol, frame, depth);
            }

            private Value RecordProperty(Value record, IPropertySymbol property, int depth)
            {
                if (record.Data?.Object is { } creation && Same(Type(creation), property.ContainingType)
                    && Symbol(creation) is IMethodSymbol ctor && creation.ArgumentList is { } arguments)
                    foreach (var parameter in ctor.Parameters)
                        if (parameter.Name == property.Name && Argument(arguments.Arguments, ctor, parameter.Ordinal) is { } argument)
                            return Eval(argument, record.Data.Frame, depth);
                return Unknown(property.ContainingType.Name + "." + property.Name);
            }

            private Value EvaluateCall(InvocationExpressionSyntax call, Frame? frame, int depth)
            {
                if ((Symbol(call) as IMethodSymbol ?? LocalMethod(call)) is not { } method)
                    return Unknown(CalledName(call)?.Identifier.ValueText);
                var definition = Definition(method);
                var receiver = Receiver(call);
                var name = definition.Name;
                var owner = definition.ContainingType;
                ExpressionSyntax? At(int index) => Argument(call, method, index);
                if ((IsType(owner, Http, "IHttpClientFactory") || Framework(owner, Http, "HttpClientFactoryExtensions")) && name == "CreateClient")
                {
                    var selected = IsType(owner, Http, "IHttpClientFactory") && At(0) is { } argument ? Eval(argument, frame, depth) : Text("");
                    return selected.Kind == ValueKind.Text ? Client(ClientBase(selected.Text!, frame, depth)) : Client(Unknown("IHttpClientFactory.CreateClient"));
                }
                if (IsType(owner, Http, "HttpMethod") && name == "Parse" && At(0) is { } methodName)
                {
                    var verb = Eval(methodName, frame, depth);
                    return verb.Kind == ValueKind.Text ? HttpVerb(verb.Text!) : Unknown(verb.Origin);
                }
                if (name == "GetSection" && ConfigType(owner) && receiver != null && At(0) is { } section)
                {
                    var key = ConfigKey(receiver, section, frame, depth);
                    return key.Kind == ValueKind.Text ? new(ValueKind.Config, key.Text, key.Origin) : key;
                }
                if (name == "GetValue" && Framework(owner, Configuration, "ConfigurationBinder"))
                {
                    var config = method.ReducedFrom != null ? receiver : At(0);
                    var key = At(method.ReducedFrom != null ? 0 : 1);
                    if (config != null && key != null) return ConfigLookup(config, key, frame, depth);
                }
                if (name == "GetEnvironmentVariable" && IsType(owner, "System", "Environment") && At(0) is { } env)
                {
                    var key = Eval(env, frame, depth);
                    if (key.Kind == ValueKind.Text) return ConfigValue(call, key.Text!);
                }
                if (name == "EscapeDataString" && IsType(owner, "System", "Uri") && At(0) is { } data)
                {
                    var value = Eval(data, frame, depth);
                    return value.Kind == ValueKind.Text ? Text(Uri.EscapeDataString(value.Text!), value.Origin) : value;
                }
                if (receiver != null && (owner.SpecialType == SpecialType.System_String || IsType(owner, "System", "Uri")))
                {
                    if (name == "ToString" && call.ArgumentList.Arguments.Count == 0) return Eval(receiver, frame, depth);
                    if (name is "Trim" or "TrimEnd" or "TrimStart" && owner.SpecialType == SpecialType.System_String)
                        return Trim(call, name, receiver, frame, depth);
                }
                if (owner.SpecialType == SpecialType.System_String && name is "Concat" or "Join") return JoinCall(call, name, frame, depth);
                if (name == "ConfigureAwait" && receiver != null && owner.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks"
                    && owner.DeclaringSyntaxReferences.IsEmpty) return Eval(receiver, frame, depth);
                if (name == "FromResult" && IsType(owner, "System.Threading.Tasks", "Task") && At(0) is { } result)
                    return Eval(result, frame, depth);
                if (name is "GetRequiredService" or "GetService" && Framework(owner, DependencyInjection, "ServiceProviderServiceExtensions"))
                {
                    if (ConfigType(method.ReturnType)) return new(ValueKind.Config, "");
                    if (OptionsType(method.ReturnType) is { } options) return BoundOptions(options, ValueKind.OptionsHandle);
                }
                var local = HelperReturn(definition, call, method, frame, depth);
                return local != default ? local : TypedUnknown(method.ReturnType, owner.Name + "." + name);
            }

            private Value Trim(InvocationExpressionSyntax call, string name, ExpressionSyntax receiver, Frame? frame, int depth)
            {
                var value = Eval(receiver, frame, depth);
                if (value.Kind != ValueKind.Text) return value;
                var arguments = call.ArgumentList.Arguments;
                if (arguments.Count > 16) return Unknown(value.Origin);
                char[]? chars = arguments.Count == 0 ? null : new char[arguments.Count];
                for (var i = 0; i < arguments.Count; i++)
                {
                    var constant = Model(arguments[i]).GetConstantValue(arguments[i].Expression, cancellation);
                    if (!constant.HasValue || constant.Value is not char trim) return Unknown(value.Origin);
                    chars![i] = trim;
                }
                return Text(name switch { "TrimEnd" => value.Text!.TrimEnd(chars), "TrimStart" => value.Text!.TrimStart(chars), _ => value.Text!.Trim(chars) }, value.Origin);
            }

            private Value JoinCall(InvocationExpressionSyntax call, string name, Frame? frame, int depth)
            {
                var arguments = call.ArgumentList.Arguments;
                if (arguments.Count > MaxAlternatives || arguments.Any(argument => argument.NameColon != null)) return default;
                var start = name == "Join" ? 1 : 0;
                if (arguments.Count <= start) return default;
                var separator = "";
                if (start != 0)
                {
                    var constant = Model(call).GetConstantValue(arguments[0].Expression, cancellation);
                    var value = Eval(arguments[0].Expression, frame, depth);
                    if (value.Kind == ValueKind.Text) separator = value.Text!;
                    else if (constant.HasValue && constant.Value is char ch) separator = ch.ToString();
                    else return Unknown(value.Origin);
                }
                var builder = new StringBuilder();
                string? origin = null;
                var count = 0;
                bool Append(ExpressionSyntax expression)
                {
                    if (count++ != 0) builder.Append(separator);
                    var value = Eval(expression, frame, depth);
                    builder.Append(Part(value));
                    origin ??= value.Origin;
                    return count <= MaxAlternatives && builder.Length <= MaxText;
                }
                for (var i = start; i < arguments.Count; i++)
                {
                    var expression = arguments[i].Expression;
                    var items = expression switch
                    {
                        ArrayCreationExpressionSyntax array => array.Initializer,
                        ImplicitArrayCreationExpressionSyntax array => array.Initializer,
                        _ => null
                    };
                    if (items != null)
                    {
                        foreach (var item in items.Expressions) if (!Append(item)) return Unknown(origin);
                    }
                    else if (expression is CollectionExpressionSyntax collection)
                    {
                        foreach (var item in collection.Elements)
                            if (item is not ExpressionElementSyntax element || !Append(element.Expression)) return Unknown(origin);
                    }
                    else if (!Append(expression)) return Unknown(origin);
                }
                return Text(builder.ToString(), origin);
            }
        }
    }
}