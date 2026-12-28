using Resonite.Code.Scripting;

namespace Resonite.Code.Python.Syntax;

// Reads more than the subset, so what is outside it is refused by name at its place.
public sealed class PyParser
{
    private static readonly HashSet<string> Reserved =
    [
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif", "else", "except",
        "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield",
    ];

    private readonly IReadOnlyList<PyToken> _tokens;
    private int _index;

    // The names a graph or module body has bound, and null at the top of a file.
    private HashSet<string>? _bound;

    private PyParser(IReadOnlyList<PyToken> tokens) => _tokens = tokens;

    private PyToken Current => _tokens[_index];

    public static ScriptProgram Parse(string source)
    {
        var parser = new PyParser(PyLexer.Tokenize(source));
        var statements = new List<ScriptStatement>();
        while (parser.Current.Kind != PyTokenKind.End)
            statements.AddRange(parser.Statement(Context.File));
        return new ScriptProgram(statements);
    }

    private enum Context
    {
        File,
        Graph,
        Steps,
    }

    private PyToken Peek(int ahead) => _tokens[Math.Min(_index + ahead, _tokens.Count - 1)];

    private PyToken Advance()
    {
        var token = Current;
        if (_index < _tokens.Count - 1)
            _index++;
        return token;
    }

    private bool Accept(string text)
    {
        if (!Current.Is(text))
            return false;
        Advance();
        return true;
    }

    private PyToken Expect(string text) => Current.Is(text) ? Advance() : throw Error($"expected '{text}'");

    private ScriptSyntaxException Error(string message) =>
        new(Current.Position, $"{message}, and found {(Current.Kind is PyTokenKind.NewLine or PyTokenKind.End ? "the end of the line" : "'" + Current.Text + "'")}");

    private string Name()
    {
        if (Current.Kind != PyTokenKind.Name || Reserved.Contains(Current.Text))
            throw Error("expected a name");
        return Advance().Text;
    }

    private void EndLine()
    {
        if (Accept(";") && Current.Kind is not (PyTokenKind.NewLine or PyTokenKind.End))
            return;
        if (Current.Kind == PyTokenKind.NewLine)
            Advance();
        else if (Current.Kind is not (PyTokenKind.End or PyTokenKind.Dedent))
            throw Error("expected the end of the line");
    }

    private List<ScriptStatement> Block(Context context)
    {
        Expect(":");
        var statements = new List<ScriptStatement>();
        if (Current.Kind != PyTokenKind.NewLine)
        {
            statements.AddRange(Statement(context));
            return statements;
        }

        Advance();
        if (Current.Kind != PyTokenKind.Indent)
            throw Error("expected an indented block");
        Advance();
        while (Current.Kind is not (PyTokenKind.Dedent or PyTokenKind.End))
            statements.AddRange(Statement(context));
        if (Current.Kind == PyTokenKind.Dedent)
            Advance();
        return statements;
    }

    private IEnumerable<ScriptStatement> Statement(Context context)
    {
        var first = Current;
        if (first.Kind == PyTokenKind.Indent)
            throw Error("an indented block belongs to nothing");
        var statement = StatementAt(first, context);
        return [statement with { Comments = first.Comments }];
    }

    private ScriptStatement StatementAt(PyToken first, Context context)
    {
        var position = first.Position;
        if (first.Kind == PyTokenKind.Name)
        {
            switch (first.Text)
            {
                case "pass":
                    Advance();
                    EndLine();
                    return new ScriptEmpty(position);
                case "import" or "from":
                    SkipLine();
                    return new ScriptImport(position);
                case "def":
                    return Def(context);
                case "return":
                {
                    Advance();
                    var value = Current.Kind is PyTokenKind.NewLine or PyTokenKind.End or PyTokenKind.Dedent ? null : ObjectValue();
                    EndLine();
                    return new ScriptReturn(value, position);
                }
                case "if":
                    return If(context);
                case "for":
                    return For(context);
                case "with":
                    return With(context);
                case "while":
                    return Refused(RefusalCodes.UnboundedLoop, "while", position);
                case "try" or "raise" or "except" or "finally":
                    return Refused(RefusalCodes.Exception, first.Text, position);
                case "class" or "global" or "nonlocal" or "del" or "assert" or "break" or "continue" or "async" or "await" or "yield" or "elif" or "else":
                    return Refused(RefusalCodes.UnsupportedSyntax, first.Text, position);
                case "match" when Peek(1).Kind is PyTokenKind.Name or PyTokenKind.Number or PyTokenKind.String:
                    return Refused(RefusalCodes.UnsupportedSyntax, "match", position);
            }
        }

        if (first.Is("@"))
            return Refused(RefusalCodes.UnsupportedSyntax, "a decorator", position);
        return Simple(context);
    }

    private void SkipLine()
    {
        while (Current.Kind is not (PyTokenKind.NewLine or PyTokenKind.End))
            Advance();
        Advance();
    }

    // Skips the statement, its indented block and the clauses that continue it.
    private ScriptRefusedStatement Refused(string code, string construct, ScriptPosition position)
    {
        do
        {
            SkipLine();
            if (Current.Kind != PyTokenKind.Indent)
                continue;
            var depth = 0;
            do
            {
                var kind = Advance().Kind;
                depth += kind == PyTokenKind.Indent ? 1 : kind == PyTokenKind.Dedent ? -1 : 0;
            }
            while (depth > 0 && Current.Kind != PyTokenKind.End);
        }
        while (Current.Is("except") || Current.Is("finally") || Current.Is("else") || Current.Is("elif") || Current.Is("def") && construct == "a decorator");
        return new ScriptRefusedStatement(code, construct, position);
    }

    private ScriptStatement Simple(Context context)
    {
        var position = Current.Position;
        if (Current.Kind == PyTokenKind.String && Peek(1).Kind is PyTokenKind.NewLine or PyTokenKind.End)
        {
            Advance();
            EndLine();
            return new ScriptEmpty(position);
        }

        var target = Expression();
        if (Current.Is(":"))
            return Refused(RefusalCodes.UnsupportedSyntax, "an annotated assignment", position);
        if (Current.Kind == PyTokenKind.Operator && Current.Text is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "//=" or "**=" or "&=" or "|=" or "^=" or "<<=" or ">>=")
        {
            var operation = Advance();
            var value = Expression();
            if (Current.Is("=") || Current.Is(","))
                return Refused(RefusalCodes.UnsupportedSyntax, "an assignment to several names", position);
            EndLine();
            return Assignment(target, operation.Text, value, context, position);
        }

        if (Current.Is(","))
            return Refused(RefusalCodes.UnsupportedSyntax, "a tuple", position);
        EndLine();
        return new ScriptExpressionStatement(target, position);
    }

    private ScriptStatement Assignment(ScriptExpression target, string operation, ScriptExpression value, Context context, ScriptPosition position)
    {
        // A `=` in a when block writes, unless it gives a new name to a call.
        if (operation == "=" && target is ScriptIdentifier name && (context != Context.Steps || value is ScriptCall && (_bound?.Add(name.Name) ?? true)))
        {
            _bound?.Add(name.Name);
            var kind = context == Context.Graph ? "let" : "const";
            return new ScriptVariableStatement(kind, [new ScriptDeclarator(name.Name, null, value, position)], false, position);
        }

        return new ScriptExpressionStatement(new ScriptAssignment(operation, target, value, position), position);
    }

    private ScriptStatement Def(Context context)
    {
        var position = Advance().Position;
        var name = Name();
        Expect("(");
        var parameters = new List<ScriptParameter>();
        while (!Current.Is(")"))
        {
            var at = Current.Position;
            var rest = Accept("*") || Accept("**");
            // A bare * only says the inputs after it are passed by name.
            if (rest && Accept(","))
                continue;
            var parameter = Current.Is(",") || Current.Is(")") ? "" : Name();
            var type = Accept(":") ? Type() : null;
            var fallback = Accept("=") ? Expression() : null;
            parameters.Add(new ScriptParameter(parameter, type, fallback, false, rest, at));
            if (!Accept(","))
                break;
        }

        Expect(")");
        var returnType = Accept("->") ? ReturnType() : null;
        var outer = _bound;
        _bound = [.. parameters.Select(parameter => parameter.Name)];
        var body = Block(Context.Graph);
        _bound = outer;
        if (context != Context.File)
            return new ScriptRefusedStatement(RefusalCodes.Closure, $"the function {name} inside a graph", position);
        return new ScriptFunctionDeclaration(name, parameters, returnType, new ScriptBlock(body, position), false, false, false, false, position);
    }

    private ScriptType ReturnType()
    {
        var position = Current.Position;
        if (Accept("None"))
            return new ScriptNamedType("void", [], position);
        if (!Accept("{"))
            return Type();
        var members = new List<ScriptTypeMember>();
        while (!Current.Is("}"))
        {
            var at = Current.Position;
            var name = Current.Kind == PyTokenKind.String ? Advance().Value : Name();
            Expect(":");
            members.Add(new ScriptTypeMember(name, Type(), at));
            if (!Accept(","))
                break;
        }

        Expect("}");
        return new ScriptObjectType(members, position);
    }

    private ScriptType Type()
    {
        var options = new List<ScriptType> { OneType() };
        while (Accept("|"))
            options.Add(OneType());
        return options.Count == 1 ? options[0] : new ScriptUnionType(options, options[0].Position);
    }

    private ScriptType OneType()
    {
        var position = Current.Position;
        if (Accept("None"))
            return new ScriptNamedType("null", [], position);
        var name = Name();
        while (Accept("."))
            name += "." + Name();
        if (!Accept("["))
            return new ScriptNamedType(name, [], position);
        var arguments = new List<ScriptType>();
        while (!Current.Is("]"))
        {
            arguments.Add(Type());
            if (!Accept(","))
                break;
        }

        Expect("]");
        return new ScriptNamedType(name, arguments, position);
    }

    private ScriptStatement If(Context context)
    {
        var position = Advance().Position;
        var condition = Expression();
        var then = new ScriptBlock(Block(context), position);
        ScriptStatement? otherwise = null;
        if (Current.Is("elif"))
            otherwise = If(context);
        else if (Current.Is("else"))
        {
            var at = Advance().Position;
            otherwise = new ScriptBlock(Block(context), at);
        }

        return new ScriptIf(condition, then, otherwise, position);
    }

    private ScriptStatement For(Context context)
    {
        var position = Advance().Position;
        if (Current.Kind != PyTokenKind.Name || !Peek(1).Is("in") || !Peek(2).Is("range") || !Peek(3).Is("("))
            return Refused(RefusalCodes.UnboundedLoop, "a for over anything but range(n)", position);
        var at = Current.Position;
        var name = Name();
        Advance();
        Advance();
        Advance();
        var bounds = new List<ScriptExpression>();
        while (!Current.Is(")"))
        {
            bounds.Add(Expression());
            if (!Accept(","))
                break;
        }

        Expect(")");
        var count = bounds switch
        {
            [var only] => only,
            [ScriptNumber { Text: "0" }, var end] => end,
            [ScriptNumber { Text: "0" }, var end, ScriptNumber { Text: "1" }] => end,
            _ => null,
        };
        _bound?.Add(name);
        var body = new ScriptBlock(Block(context), position);
        if (Current.Is("else"))
            return Refused(RefusalCodes.UnsupportedSyntax, "else on a for", Current.Position);
        if (count is null)
            return new ScriptRefusedStatement(RefusalCodes.UnsupportedSyntax, "range with a start or a step, which the For node's count from 0 by 1 cannot hold,", position);
        var index = new ScriptIdentifier(name, at);
        var start = new ScriptVariableStatement("let", [new ScriptDeclarator(name, null, new ScriptNumber("0", at), at)], false, at);
        return new ScriptFor(start, new ScriptBinary("<", index, count, at), new ScriptUnary("++", index, false, at), body, position);
    }

    // with parent.graph("N"), with when(E.Output), with Node(...) as name holding with name.Output blocks.
    private ScriptStatement With(Context context)
    {
        var position = Advance().Position;
        var subject = Expression();
        var id = Accept("as") ? Name() : null;
        if (subject is ScriptCall { Callee: ScriptMember { Name: "graph" } or ScriptIdentifier { Name: "graph" } } graph)
        {
            var outer = _bound;
            _bound = [];
            var body = Body(graph.Position, Block(Context.Graph));
            _bound = outer;
            var call = graph with { Arguments = [.. graph.Arguments, body] };
            if (id is null)
                return new ScriptExpressionStatement(call, position);
            return new ScriptVariableStatement("const", [new ScriptDeclarator(id, null, call, position)], false, position);
        }

        if (subject is ScriptCall { Callee: ScriptIdentifier { Name: "when" } } when)
        {
            if (id is not null)
                return Refused(RefusalCodes.UnsupportedSyntax, "a name for a when block", position);
            var body = Body(position, Block(Context.Steps));
            return new ScriptExpressionStatement(when with { Arguments = [.. when.Arguments, body] }, position);
        }

        if (subject is ScriptCall node)
            return NodeBlocks(node, id, position);
        return Refused(RefusalCodes.UnsupportedSyntax, "a with over anything but a graph, when or a node call", position);
    }

    private static ScriptFunctionExpression Body(ScriptPosition position, IReadOnlyList<ScriptStatement> statements) =>
        new([], new ScriptBlock(statements, position), null, true, false, position);

    private ScriptStatement NodeBlocks(ScriptCall node, string? id, ScriptPosition position)
    {
        var name = id is null or "_" ? null : id;
        if (name is not null)
            _bound?.Add(name);
        Expect(":");
        if (Current.Kind != PyTokenKind.NewLine)
            throw Error("a node's output blocks are written on their own lines");
        Advance();
        if (Current.Kind != PyTokenKind.Indent)
            throw Error("expected an indented block");
        Advance();
        var outputs = new List<ScriptProperty>();
        while (Current.Kind is not (PyTokenKind.Dedent or PyTokenKind.End))
        {
            if (Accept("pass"))
            {
                EndLine();
                continue;
            }

            var at = Current.Position;
            if (!Current.Is("with") || !Peek(1).Is(id ?? "_") || !Peek(2).Is("."))
                throw Error($"a node block holds only its output blocks, with {id ?? "_"}.Output:");
            Advance();
            Advance();
            Advance();
            var output = Name();
            var body = Body(at, Block(Context.Steps));
            outputs.Add(new ScriptProperty(ScriptPropertyKind.Value, output, null, body, at));
        }

        if (Current.Kind == PyTokenKind.Dedent)
            Advance();
        var blocks = new ScriptObject(outputs, position);
        var inputs = node.Arguments.Count == 0 ? new ScriptObject([], node.Position) : null;
        var call = node.Callee is ScriptIdentifier { Name: "via" }
            ? node with { Arguments = [.. node.Arguments, blocks] }
            : node with { Arguments = [.. inputs is null ? node.Arguments : [inputs], blocks] };
        if (name is null)
            return new ScriptExpressionStatement(call, position);
        return new ScriptVariableStatement("const", [new ScriptDeclarator(name, null, call, position)], false, position);
    }

    // A dict written where an object literal is meant: a module's return and an external's where.
    private ScriptExpression ObjectValue()
    {
        if (!Current.Is("{"))
            return Expression();
        var position = Advance().Position;
        var properties = new List<ScriptProperty>();
        while (!Current.Is("}"))
        {
            var at = Current.Position;
            var key = Current.Kind == PyTokenKind.String ? Advance().Value : Name();
            Expect(":");
            properties.Add(new ScriptProperty(ScriptPropertyKind.Value, key, null, Expression(), at));
            if (!Accept(","))
                break;
        }

        Expect("}");
        return new ScriptObject(properties, position);
    }

    private ScriptExpression Expression()
    {
        if (Current.Is("lambda"))
        {
            var position = Advance().Position;
            while (!Current.Is(":") && Current.Kind is not (PyTokenKind.NewLine or PyTokenKind.End))
                Advance();
            Expect(":");
            return new ScriptFunctionExpression([], null, Expression(), true, false, position);
        }

        var value = Binary(0);
        if (Current.Is(":="))
        {
            var position = Advance().Position;
            Expression();
            return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "the walrus :=", position);
        }

        if (!Current.Is("if"))
            return value;
        var at = Advance().Position;
        var condition = Binary(0);
        Expect("else");
        return new ScriptConditional(condition, value, Expression(), at);
    }

    // Python's precedence from the lowest up, with `not` at the empty level.
    private static readonly string[][] Levels =
    [
        ["or"], ["and"], [], ["==", "!=", "<", "<=", ">", ">=", "in", "is"], ["|"], ["^"], ["&"], ["<<", ">>"], ["+", "-"], ["*", "/", "%", "//", "@"],
    ];

    private const int NotLevel = 2;
    private const int CompareLevel = 3;

    private ScriptExpression Binary(int level)
    {
        if (level == Levels.Length)
            return Unary();
        if (level == NotLevel)
        {
            if (!Current.Is("not"))
                return Binary(level + 1);
            var position = Advance().Position;
            return new ScriptUnary("!", Binary(level), true, position);
        }

        var left = Binary(level + 1);
        var compared = false;
        while (Levels[level].Any(Current.Is) || level == CompareLevel && Current.Is("not") && Peek(1).Is("in"))
        {
            var operation = Advance();
            if (operation.Text == "not" || operation.Text == "is" && Current.Is("not"))
                Advance();
            var right = Binary(level + 1);
            if (compared && level == CompareLevel)
                left = new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a chained comparison, which ProtoFlux writes as two joined by and,", operation.Position);
            else if (operation.Text is "in" or "is" or "not")
                left = new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, $"the {operation.Text} test", operation.Position);
            else
                left = new ScriptBinary(operation.Text switch { "or" => "||", "and" => "&&", var other => other }, left, right, operation.Position);
            compared = true;
        }

        return left;
    }

    private ScriptExpression Unary()
    {
        if (Current.Is("-") || Current.Is("+") || Current.Is("~"))
        {
            var operation = Advance();
            return new ScriptUnary(operation.Text, Unary(), true, operation.Position);
        }

        if (Current.Is("await"))
        {
            var position = Advance().Position;
            Unary();
            return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "await", position);
        }

        var value = Postfix();
        if (!Current.Is("**"))
            return value;
        var at = Advance().Position;
        return new ScriptBinary("**", value, Unary(), at);
    }

    private ScriptExpression Postfix()
    {
        var value = Atom();
        while (true)
        {
            if (Accept("."))
                value = new ScriptMember(value, Name(), false, value.Position);
            else if (Current.Is("("))
                value = Call(value, []);
            else if (Current.Is("["))
                value = Subscript(value);
            else
                return value;
        }
    }

    private static bool NamesAType(ScriptExpression target) => target switch
    {
        ScriptIdentifier { Name: "input" or "variable" } => true,
        ScriptIdentifier identifier => char.IsUpper(identifier.Name[0]),
        ScriptMember member => member.Name == "variable" || char.IsUpper(member.Name[0]),
        _ => false,
    };

    private ScriptExpression Subscript(ScriptExpression target)
    {
        var position = Advance().Position;
        if (target is ScriptIdentifier { Name: "var" })
        {
            var path = Expression();
            var type = Accept(",") ? Type() : null;
            Expect("]");
            var read = new ScriptIndex(new ScriptIdentifier("$", target.Position), path, target.Position);
            return type is null ? read : new ScriptAs(read, type, target.Position);
        }

        if (NamesAType(target) && Current.Kind == PyTokenKind.Name)
        {
            var types = new List<ScriptType>();
            while (!Current.Is("]"))
            {
                types.Add(Type());
                if (!Accept(","))
                    break;
            }

            Expect("]");
            return Current.Is("(") ? Call(target, types) : new ScriptInstantiation(target, types, target.Position);
        }

        var key = Current.Is(":") ? null : Expression();
        if (key is null || Current.Is(":") || Current.Is(","))
        {
            while (!Current.Is("]") && Current.Kind != PyTokenKind.End)
                Advance();
            Expect("]");
            return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a slice", position);
        }

        Expect("]");
        return new ScriptIndex(target, key, target.Position);
    }

    private ScriptExpression Call(ScriptExpression callee, IReadOnlyList<ScriptType> typeArguments)
    {
        Expect("(");
        var position = callee.Position;
        var positional = new List<ScriptExpression>();
        var named = new List<ScriptProperty>();
        var external = callee is ScriptMember { Name: "external" };
        while (!Current.Is(")"))
        {
            var at = Current.Position;
            if (Current.Kind == PyTokenKind.Name && Peek(1).Is("="))
            {
                var key = Advance().Text;
                Advance();
                var value = external && key == "where" ? ObjectValue() : Expression();
                named.Add(new ScriptProperty(ScriptPropertyKind.Value, key, null, value, at));
            }
            else if (Accept("**"))
            {
                named.Add(new ScriptProperty(ScriptPropertyKind.Spread, null, null, Expression(), at));
            }
            else if (Accept("*"))
            {
                positional.Add(new ScriptSpread(Expression(), at));
            }
            else
            {
                positional.Add(Expression());
                if (Current.Is("for"))
                {
                    SkipBracketed(")");
                    return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a comprehension", at);
                }
            }

            if (!Accept(","))
                break;
        }

        Expect(")");
        return Build(callee, typeArguments, positional, named, position);
    }

    private static ScriptExpression Build(ScriptExpression callee, IReadOnlyList<ScriptType> typeArguments, List<ScriptExpression> positional,
        List<ScriptProperty> named, ScriptPosition position)
    {
        if (callee is ScriptIdentifier { Name: "typeof" } && positional.Count == 1 && named.Count == 0)
            return new ScriptTypeOf(positional[0], position);
        if (callee is ScriptIdentifier { Name: "idiv" })
        {
            return positional is [var dividend, var divisor] && named.Count == 0
                ? new ScriptBinary("idiv", dividend, divisor, position)
                : new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "idiv with other than two positional arguments", position);
        }
        if (callee is ScriptIdentifier { Name: "struct" } && positional.Count == 0)
            return new ScriptObject(named, position);
        if (callee is ScriptMember { Name: "external" })
        {
            var unknown = named.FirstOrDefault(property => property.Key is not ("where" or "index"));
            if (unknown is not null)
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, $"the external argument {unknown.Key}", unknown.Position);
            var where = named.FirstOrDefault(property => property.Key == "where")?.Value;
            var index = named.FirstOrDefault(property => property.Key == "index")?.Value;
            if (where is not null || index is not null)
                positional.Add(where ?? new ScriptKeywordLiteral("null", position));
            if (index is not null)
                positional.Add(index);
            return new ScriptCall(callee, typeArguments, positional, false, position);
        }

        if (named.Count > 0)
        {
            var takesBoth = callee is ScriptMember { Name: "add" or "slot" } or ScriptIdentifier { Name: "object" };
            if (positional.Count > 0 && !takesBoth)
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a call that mixes positional and named arguments", position);
            positional.Add(new ScriptObject(named, named[0].Position));
        }

        return new ScriptCall(callee, typeArguments, positional, false, position);
    }

    private void SkipBracketed(string closing)
    {
        var depth = 0;
        while (Current.Kind != PyTokenKind.End && !(depth == 0 && Current.Is(closing)))
        {
            var token = Advance();
            depth += token.Text is "(" or "[" or "{" ? 1 : token.Text is ")" or "]" or "}" ? -1 : 0;
        }

        Expect(closing);
    }

    private ScriptExpression Atom()
    {
        var token = Current;
        var position = token.Position;
        switch (token.Kind)
        {
            case PyTokenKind.Number:
                Advance();
                return new ScriptNumber(token.Value, position);
            case PyTokenKind.String:
            {
                var value = Advance().Value;
                while (Current.Kind == PyTokenKind.String)
                    value += Advance().Value;
                return new ScriptString(value, position);
            }
            case PyTokenKind.FormattedString:
                Advance();
                return new ScriptTemplate(token.Value, true, position);
            case PyTokenKind.Name when token.Text is "True" or "False":
                Advance();
                return new ScriptKeywordLiteral(token.Text == "True" ? "true" : "false", position);
            case PyTokenKind.Name when token.Text == "None":
                Advance();
                return new ScriptKeywordLiteral("null", position);
            case PyTokenKind.Name when !Reserved.Contains(token.Text):
                Advance();
                return new ScriptIdentifier(token.Text, position);
            case PyTokenKind.Operator when token.Text == "(":
                return Parenthesized();
            case PyTokenKind.Operator when token.Text == "[":
                return List();
            case PyTokenKind.Operator when token.Text == "{":
                return Dictionary();
            default:
                throw Error("expected a value");
        }
    }

    private ScriptExpression Parenthesized()
    {
        var position = Advance().Position;
        if (Accept(")"))
            return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a tuple", position);
        var inner = Expression();
        if (Current.Is("for") || Current.Is(","))
        {
            var construct = Current.Is("for") ? "a comprehension" : "a tuple";
            SkipBracketed(")");
            return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, construct, position);
        }

        Expect(")");
        return new ScriptParenthesized(inner, position);
    }

    private ScriptExpression List()
    {
        var position = Advance().Position;
        var items = new List<ScriptExpression>();
        while (!Current.Is("]"))
        {
            var at = Current.Position;
            items.Add(Accept("*") ? new ScriptSpread(Expression(), at) : Expression());
            if (Current.Is("for"))
            {
                SkipBracketed("]");
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a comprehension", position);
            }

            if (!Accept(","))
                break;
        }

        Expect("]");
        return new ScriptArray(items, position);
    }

    // A structure is written struct(...), so a dict is always a dictionary.
    private ScriptExpression Dictionary()
    {
        var position = Advance().Position;
        var entries = new List<ScriptExpression>();
        while (!Current.Is("}"))
        {
            var at = Current.Position;
            var key = Expression();
            if (!Accept(":"))
            {
                SkipBracketed("}");
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a set or a spread", position);
            }

            var value = Expression();
            if (Current.Is("for"))
            {
                SkipBracketed("}");
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "a comprehension", position);
            }

            entries.Add(new ScriptArray([key, value], at));
            if (!Accept(","))
                break;
        }

        Expect("}");
        return new ScriptNew(new ScriptIdentifier("Map", position), [], [new ScriptArray(entries, position)], position);
    }
}
