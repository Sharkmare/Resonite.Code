using System.Globalization;
using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;

namespace Resonite.Code.Checking;

// An operator resolved to the engine node for its operands, with the node's type arguments bound.
public sealed record ResolvedOperator(CatalogNode Node, IReadOnlyList<string> TypeArguments, string? ResultType);

// Operators resolve as `NodeOverloadHelper.RankOverload` does, by lowest `TypeHelper.RankType`.
internal sealed partial class GraphChecker
{
    // An element of the object (@id): a reference, never a value.
    private const string ElementReference = "@element";

    private static readonly Dictionary<string, string> BinaryOverloads = new(StringComparer.Ordinal)
    {
        ["+"] = "Core.Operators.Add",
        ["-"] = "Core.Operators.Sub",
        ["*"] = "Core.Operators.Mul",
        ["/"] = "Core.Operators.Div",
        ["%"] = "Core.Operators.Mod",
        ["<"] = "Core.Operators.LessThan",
        ["<="] = "Core.Operators.LessOrEqual",
        [">"] = "Core.Operators.GreaterThan",
        [">="] = "Core.Operators.GreaterOrEqual",
        ["=="] = "Core.Equals",
        ["!="] = "Core.NotEquals",
        ["&&"] = "Core.Operators.AND",
        ["||"] = "Core.Operators.OR",
    };

    private static readonly Dictionary<string, string> UnaryOverloads = new(StringComparer.Ordinal)
    {
        ["-"] = "Core.Operators.Negate",
        ["!"] = "Core.Operators.NOT",
    };

    private const string ConditionalOverload = "Core.Conditional";

    // ProtoFlux.Core PrimitiveClass and TypeHelper.GetPrimitiveRanking.
    private static readonly Dictionary<string, (string Class, int Rank)> Primitives = new(StringComparer.Ordinal)
    {
        ["bool"] = ("Boolean", 1), ["char"] = ("Char", 1), ["string"] = ("String", 1),
        ["byte"] = ("UnsignedInteger", 2), ["sbyte"] = ("SignedInteger", 2),
        ["ushort"] = ("UnsignedInteger", 3), ["short"] = ("SignedInteger", 3),
        ["uint"] = ("UnsignedInteger", 4), ["int"] = ("SignedInteger", 4),
        ["ulong"] = ("UnsignedInteger", 5), ["long"] = ("SignedInteger", 5),
        ["float"] = ("FloatingPoint", 6), ["double"] = ("FloatingPoint", 7), ["decimal"] = ("FloatingPoint", 8),
    };

    private readonly Dictionary<Expression, string?> _expressionTypes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ReferenceExpression, ResolvedReference?> _references = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _inputTypes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _typing = new(StringComparer.Ordinal);

    private void RecordInputType(InputItem input)
    {
        if (input.Type is not null)
            _inputTypes[input.Name] = TypeText.Format(input.Type);
    }

    private bool IsValueType(string type) => type != ElementReference && ValueShapes.IsValueTypeName(type, catalog);

    // Null for an unknown type, since nothing can be checked against it.
    private string? TypeOf(Expression expression)
    {
        switch (expression)
        {
            case LiteralExpression literal:
                var inferred = ValueShapes.LiteralType(literal);
                if (inferred is not null)
                    findings.Rounded(literal, inferred, "this constant");
                return inferred;
            case NameExpression name when _names.TryGetValue(name.Name, out var entry):
                if (!_typing.Add(name.Name))
                    return null;
                try
                {
                    return entry.Kind switch
                    {
                        NameKind.Let => TypeOf(entry.Value!),
                        NameKind.Step => SingleOutput(entry.Step!.Call),
                        _ => _inputTypes.GetValueOrDefault(name.Name),
                    };
                }
                finally
                {
                    _typing.Remove(name.Name);
                }

            case ReferenceExpression reference:
                if (_inputTypes.TryGetValue(reference.Id, out var inputType) && reference.Members.Count == 0)
                    return inputType;
                return _references.GetValueOrDefault(reference) switch
                {
                    { IsMember: true, FieldType: var fieldType } => fieldType,
                    { IsMember: false, Element: var element } => ElementType(element),
                    _ => null,
                };
            case VariableExpression variable:
                return variable.Type is not null ? TypeText.Format(variable.Type) : owner?.Model.Variables.GetValueOrDefault(variable.Path);
            case CallExpression call when call.Type.Arguments.Count == 0 && ConstructorName().IsMatch(call.Type.Name):
                return call.Type.Name == "euler" ? "floatQ" : call.Type.Name;
            case CallExpression call:
                return SingleOutput(call);
            case MemberExpression member:
                return OutputType(member);
            case UnaryExpression or BinaryExpression or ConditionalExpression:
                return _expressionTypes.GetValueOrDefault(expression);
            default:
                return null;
        }
    }

    private static string ElementType(ObjectElement element) => element switch
    {
        SlotElement => "Slot",
        ExternalElement { IsSlot: true } => "Slot",
        ComponentElement { Component.Binding: { } binding } => binding.DisplayName,
        ExternalElement { Binding: { } binding } => binding.DisplayName,
        _ => ElementReference,
    };

    private Callable? KnownCallable(Expression target) => target switch
    {
        CallExpression call => _callables.GetValueOrDefault(call),
        NameExpression name when _names.TryGetValue(name.Name, out var entry) =>
            entry.Step is not null ? _callables.GetValueOrDefault(entry.Step.Call)
            : entry.Value is CallExpression letCall ? _callables.GetValueOrDefault(letCall)
            : null,
        _ => null,
    };

    private string? SingleOutput(CallExpression call)
    {
        if (_callables.GetValueOrDefault(call)?.Node is not { } node || node.Outputs.Count != 1)
            return null;
        return Bind(node, call.Type, node.Outputs.Values.First());
    }

    private string? OutputType(MemberExpression member)
    {
        if (KnownCallable(member.Target)?.Node is not { } node || !node.Outputs.TryGetValue(member.Member, out var type))
            return null;
        var call = member.Target as CallExpression ?? (member.Target is NameExpression name && _names.TryGetValue(name.Name, out var entry)
            ? entry.Step?.Call ?? entry.Value as CallExpression
            : null);
        return call is null ? null : Bind(node, call.Type, type);
    }

    private static string Bind(CatalogNode node, TypeName written, string type) =>
        TypeText.Substitute(type, node.TypeParameters, written.Arguments.Select(TypeText.Format).ToList());

    // The engine casts unchecked, so .NET throws.
    private void WarnOfDecimalCast(Expression value)
    {
        if (TypeOf(value) is not ("float" or "double") || ConstantNumber(value, []) is not { } number || Math.Abs(number) < (double)decimal.MaxValue)
            return;
        findings.Warning(FindingCodes.DecimalCast, value.Position,
            string.Create(CultureInfo.InvariantCulture, $"the engine throws when it casts {number} to a decimal"));
    }

    private double? ConstantNumber(Expression value, HashSet<string> seen)
    {
        switch (value)
        {
            case LiteralExpression { Value: decimal whole }:
                return (double)whole;
            case LiteralExpression { Value: double number }:
                return number;
            case UnaryExpression { Operator: "-" } negation:
                return -ConstantNumber(negation.Operand, seen);
            case NameExpression name when _names.TryGetValue(name.Name, out var entry) && entry.Kind == NameKind.Let && seen.Add(name.Name):
                var held = ConstantNumber(entry.Value!, seen);
                seen.Remove(name.Name);
                return held;
            case CallExpression { Type.Name: "ValueInput", Arguments: [var argument] }:
                return ConstantNumber(argument.Value, seen);
            case BinaryExpression binary when TypeOf(binary) is "float" or "double":
                if (ConstantNumber(binary.Left, seen) is not { } left || ConstantNumber(binary.Right, seen) is not { } right)
                    return null;
                double? computed = binary.Operator switch { "+" => left + right, "-" => left - right, "*" => left * right, "/" => left / right, _ => null };
                return computed is { } wide && TypeOf(binary) == "float" ? (float)wide : computed;
            default:
                return null;
        }
    }

    // A value given to a port, a write or a drive whose type is `target`.
    private void CheckAssignable(Expression value, string? target, SourcePosition position, string owner)
    {
        if (target is null || target.Contains('<') && !IsValueType(target))
            return;
        if (target == "decimal")
            WarnOfDecimalCast(value);
        if (value is LiteralExpression)
        {
            if (!IsValueType(target))
                return;
            if (ValueShapes.Check(value, target, catalog) is { } problem)
                findings.Error(FindingCodes.ValueShape, position, $"{owner} is a {target}: {problem}");
            else
                findings.Rounded(value, target, owner);
            return;
        }

        if (TypeOf(value) is not { } source || Accepts(target, source))
            return;
        if (!IsValueType(target) && !IsValueType(source))
            return;
        var described = source == ElementReference ? "an element of the object" : Article(source);
        findings.Error(FindingCodes.TypeMismatch, position, $"{owner} takes {Article(target)}, and is given {described}");
    }

    internal static string Article(string type) => ("aeiouAEIOU".Contains(type[0]) ? "an " : "a ") + type;

    // An input takes its own type or a primitive it widens to (`OverloadSearchContext.CanAccomodate`).
    private static bool Accepts(string input, string output)
    {
        if (input == output)
            return true;
        if (!Primitives.TryGetValue(input, out var to) || !Primitives.TryGetValue(output, out var from))
            return false;
        var classFits = to.Class == from.Class
            || (to.Class == "SignedInteger" && from.Class == "UnsignedInteger")
            || (to.Class == "FloatingPoint" && from.Class is "SignedInteger" or "UnsignedInteger");
        return classFits && to.Rank > from.Rank;
    }

    private void ResolveOperator(Expression expression)
    {
        string group;
        List<(string? Port, Expression Operand)> operands;
        string written;
        switch (expression)
        {
            case BinaryExpression binary when BinaryOverloads.TryGetValue(binary.Operator, out var binaryGroup):
                group = binaryGroup;
                operands = [("A", binary.Left), ("B", binary.Right)];
                written = binary.Operator;
                break;
            case UnaryExpression unary when UnaryOverloads.TryGetValue(unary.Operator, out var unaryGroup):
                group = unaryGroup;
                operands = [(null, unary.Operand)];
                written = unary.Operator;
                break;
            case ConditionalExpression conditional:
                group = ConditionalOverload;
                operands = [("Condition", conditional.Condition), ("OnTrue", conditional.WhenTrue), ("OnFalse", conditional.WhenFalse)];
                written = "?:";
                break;
            default:
                return;
        }

        var types = OperandTypes(operands.Select(operand => operand.Operand).ToList());
        if (types.Any(type => type is null))
            return;

        ResolvedOperator? best = null;
        var bestScore = long.MaxValue;
        foreach (var node in catalog.NodesInOverload(group))
        {
            if (Rank(node, operands.Select(operand => operand.Port).ToList(), types!) is not { } ranked || ranked.Score >= bestScore)
                continue;
            best = ranked.Operator;
            bestScore = ranked.Score;
        }

        if (best is null)
        {
            var described = string.Join(" and ", types);
            findings.Error(FindingCodes.UnknownOperator, expression.Position, $"no engine node for {written} on {described}: the overload group {group} has none that takes them");
            return;
        }

        findings.Operators[expression] = best;
        _expressionTypes[expression] = best.ResultType;
    }

    // A literal takes the type of a typed operand it fits, as an engine constant takes its port's type.
    private List<string?> OperandTypes(IReadOnlyList<Expression> operands)
    {
        var typed = operands.Where(operand => operand is not LiteralExpression).Select(TypeOf).FirstOrDefault(type => type is not null);
        return operands.Select(operand =>
        {
            if (operand is not LiteralExpression literal)
                return TypeOf(operand);
            if (typed is not null && typed != ElementReference && IsValueType(typed) && literal.Kind != LiteralKind.Boolean && ValueShapes.Check(literal, typed, catalog) is null)
            {
                findings.Rounded(literal, typed, "this constant");
                return typed;
            }
            return TypeOf(literal);
        }).ToList();
    }

    private (ResolvedOperator Operator, long Score)? Rank(CatalogNode node, IReadOnlyList<string?> ports, IReadOnlyList<string?> types)
    {
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        long score = 0;
        for (var index = 0; index < ports.Count; index++)
        {
            var port = ports[index] ?? (node.Inputs.Count == 1 ? node.Inputs.Keys.First() : null);
            if (port is null || !node.Inputs.TryGetValue(port, out var inputType))
                return null;
            if (!Accommodates(node, inputType, types[index]!, bindings))
                return null;
            score += RankType(node, inputType);
        }

        foreach (var parameter in node.TypeParameters)
        {
            if (!bindings.TryGetValue(parameter, out var bound))
                return null;
            if (node.ValidTypes is { } valid && !valid.Contains(bound))
                return null;
        }

        var arguments = node.TypeParameters.Select(parameter => bindings[parameter]).ToList();
        var result = node.Outputs.Count == 1 ? TypeText.Substitute(node.Outputs.Values.First(), node.TypeParameters, arguments) : null;
        return (new ResolvedOperator(node, arguments, result), score);
    }

    private bool Accommodates(CatalogNode node, string inputType, string operandType, Dictionary<string, string> bindings)
    {
        if (!node.TypeParameters.Contains(inputType))
            return Accepts(inputType, operandType);

        var constraint = node.TypeConstraints?.GetValueOrDefault(inputType);
        var isValue = IsValueType(operandType) && operandType != "string";
        if (constraint is "unmanaged" or "struct" && !isValue)
            return false;
        if (constraint == "class" && isValue)
            return false;
        if (operandType == ElementReference)
            return false;

        // `OverloadSearchContext.UpdateGenericParameter` lets a bound parameter widen to another type.
        if (!bindings.TryGetValue(inputType, out var current) || current == operandType || Accepts(current, operandType))
        {
            bindings.TryAdd(inputType, operandType);
            return true;
        }

        if (!Accepts(operandType, current))
            return false;
        bindings[inputType] = operandType;
        return true;
    }

    // `TypeHelper.RankType` ranks a primitive by rank, a type parameter by constraints, others last.
    private static long RankType(CatalogNode node, string inputType)
    {
        if (Primitives.TryGetValue(inputType, out var primitive))
            return primitive.Rank;
        if (!node.TypeParameters.Contains(inputType))
            return 1_000_000;
        return node.TypeConstraints?.GetValueOrDefault(inputType) switch
        {
            "unmanaged" => 349,
            "struct" => 399,
            "class" => 600,
            _ => 500,
        };
    }
}
