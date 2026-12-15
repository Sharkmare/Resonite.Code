using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

public static partial class Transpiler
{
    /// <summary>Resonite Code's precedence levels, lowest first (spec/LANGUAGE.md, Expressions).</summary>
    private static class Precedence
    {
        public const int Conditional = 0;
        public const int Flags = 1;
        public const int Or = 2;
        public const int And = 3;
        public const int Equality = 4;
        public const int Compare = 5;
        public const int Sum = 6;
        public const int Product = 7;
        public const int Unary = 8;
        public const int Postfix = 9;
        public const int Atom = 10;
    }

    private sealed record Rendered(string Text, int Precedence);

    // `|` is missing on purpose: it joins flags in a value, and a graph has no node for it.
    private static readonly Dictionary<string, (string Text, int Precedence)> BinaryOperators = new(StringComparer.Ordinal)
    {
        ["||"] = ("||", Precedence.Or),
        ["&&"] = ("&&", Precedence.And),
        ["=="] = ("==", Precedence.Equality),
        ["==="] = ("==", Precedence.Equality),
        ["!="] = ("!=", Precedence.Equality),
        ["!=="] = ("!=", Precedence.Equality),
        ["<"] = ("<", Precedence.Compare),
        ["<="] = ("<=", Precedence.Compare),
        [">"] = (">", Precedence.Compare),
        [">="] = (">=", Precedence.Compare),
        ["+"] = ("+", Precedence.Sum),
        ["-"] = ("-", Precedence.Sum),
        ["*"] = ("*", Precedence.Product),
        ["/"] = ("/", Precedence.Product),
        ["%"] = ("%", Precedence.Product),
    };

    private static string Parenthesize(Rendered rendered, int least) => rendered.Precedence >= least ? rendered.Text : $"({rendered.Text})";

    private sealed partial class Session
    {
        private Rendered? Expression(TsExpression expression, Scope scope)
        {
            switch (expression)
            {
                case TsNumber number:
                {
                    var text = RcodeLexical.Number(number.Text);
                    if (text is null)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, number.Position, "a bigint: write the number without n");
                        return null;
                    }
                    return new Rendered(text, Precedence.Atom);
                }
                case TsString text:
                    return new Rendered(RcodeLexical.String(text.Value), Precedence.Atom);
                case TsTemplate template:
                    if (template.HasSubstitution)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, template.Position, "a template literal with substitutions: join strings with +");
                        return null;
                    }
                    return new Rendered(RcodeLexical.String(template.Value), Precedence.Atom);
                case TsKeywordLiteral { Word: "undefined" } undefined:
                    Refuse(RefusalCodes.UnsupportedSyntax, undefined.Position, "undefined: write null");
                    return null;
                case TsKeywordLiteral keyword:
                    return new Rendered(keyword.Word, Precedence.Atom);
                case TsIdentifier identifier:
                    return Identifier(identifier, scope);
                case TsParenthesized parenthesized:
                    return Expression(parenthesized.Inner, scope);
                case TsMember member:
                    return Member(member, scope);
                case TsIndex index:
                    return Index(index, scope);
                case TsAs cast:
                    return Cast(cast, scope);
                case TsCall call:
                    return Call(call, scope);
                case TsNew construction:
                    return New(construction, scope);
                case TsObject literal:
                    return Structure(literal, scope);
                case TsArray array:
                {
                    var items = new List<string>();
                    foreach (var item in array.Items)
                    {
                        if (item is TsSpread spread)
                        {
                            Refuse(RefusalCodes.UnsupportedSyntax, spread.Position, "a spread is not in the subset");
                            return null;
                        }
                        var rendered = Expression(item, scope);
                        if (rendered is null)
                            return null;
                        items.Add(rendered.Text);
                    }
                    return new Rendered($"[{string.Join(", ", items)}]", Precedence.Atom);
                }
                case TsTypeOf typeOf:
                {
                    var type = TypeOfValue(typeOf.Operand);
                    if (type is null)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, typeOf.Position, "typeof names a type: typeof float3, typeof ValueField<int>");
                        return null;
                    }
                    return new Rendered($"typeof({type})", Precedence.Atom);
                }
                case TsUnary unary:
                    return Unary(unary, scope);
                case TsBinary binary:
                    return Binary(binary, scope);
                case TsConditional conditional:
                {
                    var condition = Expression(conditional.Condition, scope);
                    var whenTrue = Expression(conditional.WhenTrue, scope);
                    var whenFalse = Expression(conditional.WhenFalse, scope);
                    if (condition is null || whenTrue is null || whenFalse is null)
                        return null;
                    return new Rendered($"{Parenthesize(condition, Precedence.Or)} ? {whenTrue.Text} : {whenFalse.Text}", Precedence.Conditional);
                }
                case TsFunctionExpression function:
                    Refuse(RefusalCodes.Closure, function.Position,
                        "a function value: ProtoFlux has no value that is a function; only the body of graph(...), when(...) or an output block is () => { ... }");
                    return null;
                case TsAssignment assignment:
                    Refuse(RefusalCodes.UnsupportedSyntax, assignment.Position, "an assignment inside an expression: a write is a step of its own");
                    return null;
                case TsSpread spread:
                    Refuse(RefusalCodes.UnsupportedSyntax, spread.Position, "a spread is not in the subset");
                    return null;
                case TsInstantiation instantiation:
                    Refuse(RefusalCodes.UnsupportedSyntax, instantiation.Position, "a generic type named as a value: call it, or write typeof");
                    return null;
                case TsRefusedExpression refused:
                    Refuse(refused.Code, refused.Position, $"{refused.Construct} is not in the subset");
                    return null;
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, expression.Position, "this expression is not in the subset");
                    return null;
            }
        }

        private Rendered? Identifier(TsIdentifier identifier, Scope scope)
        {
            var name = identifier.Name;
            if (scope.Mode == ExpressionMode.Graph && scope.Names.TryGetValue(name, out var bound))
                return new Rendered(bound.Text, bound.Kind == NameKind.LoopIndex ? Precedence.Postfix : Precedence.Atom);
            if (scope.Object is not null && scope.Object.Elements.ContainsKey(name))
                return new Rendered("@" + name, Precedence.Atom);
            if (_bindings.TryGetValue(name, out var foreign))
            {
                Refuse(RefusalCodes.ForeignReference, identifier.Position, scope.Object is null
                    ? $"{name} is an id of the object \"{foreign.Object.Name}\", which a graph outside it cannot reach; take it as an input<T>()"
                    : $"{name} is an id of the object \"{foreign.Object.Name}\", not of \"{scope.Object.Name}\"; an object reaches another through an external or a dynamic variable");
                return null;
            }
            if (name == "$")
            {
                Refuse(RefusalCodes.UnsupportedSyntax, identifier.Position, "$ reads a dynamic variable by its path: $[\"Space/Name\"]");
                return null;
            }
            if (GraphStatements.Contains(name) || name == "unwired")
            {
                Refuse(RefusalCodes.UnsupportedSyntax, identifier.Position, $"{name} is a statement of the subset, not a value");
                return null;
            }
            if (RcodeLexical.IsKeyword(name) || !RcodeLexical.IsIdentifier(name))
            {
                Refuse(RcodeLexical.IsKeyword(name) ? RefusalCodes.ReservedName : RefusalCodes.UnsupportedSyntax, identifier.Position,
                    $"'{name}' cannot be written in Resonite Code");
                return null;
            }
            // TypeScript has no '@', so an unbound name is taken as an enum value and left to the checker.
            return new Rendered(name, Precedence.Atom);
        }

        private Rendered? Member(TsMember member, Scope scope)
        {
            if (member.Optional)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, member.Position, "optional chaining ?. is not in the subset");
                return null;
            }
            var target = Expression(member.Target, scope);
            if (target is null)
                return null;
            if (!RcodeLexical.IsIdentifier(member.Name) || RcodeLexical.IsKeyword(member.Name))
            {
                Refuse(RcodeLexical.IsKeyword(member.Name) ? RefusalCodes.ReservedName : RefusalCodes.UnsupportedSyntax, member.Position,
                    $"'{member.Name}' cannot name a member or output in Resonite Code");
                return null;
            }
            return new Rendered($"{Parenthesize(target, Precedence.Postfix)}.{member.Name}", Precedence.Postfix);
        }

        private Rendered? Index(TsIndex index, Scope scope)
        {
            var key = index.Key is TsParenthesized parenthesized ? parenthesized.Inner : index.Key;
            if (index.Target is TsIdentifier { Name: "$" })
            {
                if (key is TsString path)
                    return new Rendered("$" + RcodeLexical.Path(path.Value), Precedence.Atom);
                if (key is TsTemplate { HasSubstitution: false } templatePath)
                    return new Rendered("$" + RcodeLexical.Path(templatePath.Value), Precedence.Atom);
                Refuse(RefusalCodes.DynamicProperty, index.Key.Position,
                    "a dynamic variable path computed at run time: the path is fixed when the graph is built; write it as a string, $[\"Space/Name\"]");
                return null;
            }
            if (key is TsString memberName && RcodeLexical.IsIdentifier(memberName.Value))
                return Member(new TsMember(index.Target, memberName.Value, false, index.Position), scope);
            if (key is TsNumber element && RcodeLexical.Number(element.Text) is { } elementIndex && elementIndex.All(char.IsAsciiDigit))
            {
                var list = Expression(index.Target, scope);
                if (list is null)
                    return null;
                // Only a reference has elements in Resonite Code (`@id.List[N].Member`); a graph reads a list with a node.
                if (list.Text.StartsWith('@'))
                    return new Rendered($"{list.Text}[{elementIndex}]", Precedence.Postfix);
            }
            if (key is TsString or TsNumber)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, index.Position, "element access by index: read a list's element with a node");
                return null;
            }
            Refuse(RefusalCodes.DynamicProperty, index.Key.Position, "a property named at run time: members and outputs are fixed when the object is built");
            return null;
        }

        private Rendered? Cast(TsAs cast, Scope scope)
        {
            var inner = cast.Value is TsParenthesized parenthesized ? parenthesized.Inner : cast.Value;
            if (inner is TsIndex { Target: TsIdentifier { Name: "$" } } variable)
            {
                if (variable.Key is not TsString path)
                {
                    Refuse(RefusalCodes.DynamicProperty, variable.Key.Position, "a dynamic variable path computed at run time: write it as a string");
                    return null;
                }
                var type = TypeText(cast.Type);
                return type is null ? null : new Rendered($"$({RcodeLexical.Path(path.Value)}: {type})", Precedence.Atom);
            }
            Refuse(RefusalCodes.UnsupportedSyntax, cast.Position, "a type assertion: only a dynamic variable takes one, ($[\"Game/Score\"] as int)");
            return null;
        }

        private Rendered? Call(TsCall call, Scope scope)
        {
            if (call.Callee is not TsIdentifier callee)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, "a method call: a node is called by its type, T({ Input: value })");
                return null;
            }
            if (GraphStatements.Contains(callee.Name))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, $"{callee.Name}(...) is a statement of its own, not a value");
                return null;
            }
            if (!RcodeLexical.IsIdentifier(callee.Name) || RcodeLexical.IsKeyword(callee.Name))
            {
                Refuse(RcodeLexical.IsKeyword(callee.Name) ? RefusalCodes.ReservedName : RefusalCodes.UnsupportedSyntax, call.Position,
                    $"'{callee.Name}' cannot name a node in Resonite Code");
                return null;
            }
            var type = callee.Name;
            if (call.TypeArguments.Count > 0)
            {
                var arguments = call.TypeArguments.Select(TypeText).ToList();
                if (arguments.Any(argument => argument is null))
                    return null;
                type += $"<{string.Join(", ", arguments)}>";
            }

            var written = new List<string>();
            if (call.Arguments is [TsObject named])
            {
                foreach (var property in named.Properties)
                {
                    if (ReadPropertyValue(property) is not { } value)
                        return null;
                    if (value is TsIdentifier { Name: "unwired" })
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, value.Position, "unwired is a module input's default; leave the input out instead");
                        return null;
                    }
                    var rendered = Expression(value, scope);
                    if (rendered is null)
                        return null;
                    written.Add($"{property.Key} = {rendered.Text}");
                }
            }
            else
            {
                if (call.Arguments.Count > 1 && call.Arguments.OfType<TsObject>().Any() && call.Arguments.OfType<TsObject>().Any(argument =>
                        argument.Properties.Any(property => property.Value is TsFunctionExpression)))
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, call.Position, "output blocks belong to a node fired in a when block, not to a value");
                    return null;
                }
                foreach (var argument in call.Arguments)
                {
                    if (argument is TsSpread spread)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, spread.Position, "a spread is not in the subset");
                        return null;
                    }
                    var rendered = Expression(argument, scope);
                    if (rendered is null)
                        return null;
                    written.Add(rendered.Text);
                }
            }
            return new Rendered($"{type}({string.Join(", ", written)})", Precedence.Atom);
        }

        private Rendered? New(TsNew construction, Scope scope)
        {
            if (construction.Callee is TsIdentifier { Name: "Map" } && construction.Arguments is null or [] or [TsArray])
            {
                var entries = new List<string>();
                var items = construction.Arguments is [TsArray array] ? array.Items : [];
                foreach (var item in items)
                {
                    if (item is not TsArray { Items.Count: 2 } pair)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, item.Position, "a Map entry is [key, value]");
                        return null;
                    }
                    var key = Expression(pair.Items[0], scope);
                    var value = Expression(pair.Items[1], scope);
                    if (key is null || value is null)
                        return null;
                    entries.Add($"{Parenthesize(key, Precedence.Unary)}: {value.Text}");
                }
                return new Rendered(entries.Count == 0 ? "{}" : $"{{ {string.Join(", ", entries)} }}", Precedence.Atom);
            }
            Refuse(RefusalCodes.UnsupportedSyntax, construction.Position, "new: a component is added with x.add(Type, { ... }), a dictionary is new Map([[key, value]])");
            return null;
        }

        private Rendered? Structure(TsObject literal, Scope scope)
        {
            var members = new List<string>();
            foreach (var property in literal.Properties)
            {
                if (ReadPropertyValue(property) is not { } value)
                    return null;
                var rendered = Expression(value, scope);
                if (rendered is null)
                    return null;
                members.Add($"{property.Key} = {rendered.Text}");
            }
            return new Rendered(members.Count == 0 ? "{}" : $"{{ {string.Join("; ", members)} }}", Precedence.Atom);
        }

        private Rendered? Unary(TsUnary unary, Scope scope)
        {
            if (unary.Operator is "++" or "--")
            {
                Refuse(RefusalCodes.UnsupportedSyntax, unary.Position, $"{unary.Operator} inside an expression: write it as a step of its own");
                return null;
            }
            if (unary.Operator is not ("!" or "-"))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, unary.Position, $"the unary {unary.Operator} has no ProtoFlux operator");
                return null;
            }
            var operand = Expression(unary.Operand, scope);
            return operand is null ? null : new Rendered(unary.Operator + Parenthesize(operand, Precedence.Unary), Precedence.Unary);
        }

        private Rendered? Binary(TsBinary binary, Scope scope)
        {
            (string Text, int Precedence) level;
            if (binary.Operator == "|" && scope.Mode == ExpressionMode.Value)
                level = ("|", Precedence.Flags);
            else if (!BinaryOperators.TryGetValue(binary.Operator, out level))
            {
                var hint = binary.Operator switch
                {
                    "**" => ": raise to a power with a node",
                    "??" => ": choose with a conditional or a null check node",
                    "|" => ": joining flags is a value of a member, not a graph operator",
                    _ => "",
                };
                Refuse(RefusalCodes.UnsupportedSyntax, binary.Position, $"the {binary.Operator} operator has no ProtoFlux operator{hint}");
                return null;
            }
            var left = Expression(binary.Left, scope);
            var right = Expression(binary.Right, scope);
            if (left is null || right is null)
                return null;
            return new Rendered($"{Parenthesize(left, level.Precedence)} {level.Text} {Parenthesize(right, level.Precedence + 1)}", level.Precedence);
        }
    }
}
