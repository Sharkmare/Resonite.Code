namespace Resonite.Code.Syntax;

public sealed partial class Parser
{
    private static readonly string[][] BinaryLevels =
    [
        ["|"],
        ["||"],
        ["&&"],
        ["==", "!="],
        ["<", "<=", ">", ">="],
        ["+", "-"],
        ["*", "/", "%"],
    ];

    private readonly List<Token> _tokens;
    private int _index;

    private Parser(List<Token> tokens) => _tokens = tokens;

    public static CodeFile Parse(string source) => new Parser(Lexer.Tokenize(source)).ParseFile();

    public static Expression ParseExpression(string source)
    {
        var parser = new Parser(Lexer.Tokenize(source));
        parser.SkipLineEnds();
        var expression = parser.ParseExpressionItem();
        parser.SkipLineEnds();
        parser.Expect(TokenKind.End);
        return expression;
    }

    private Token Current => _tokens[_index];

    private Token PeekToken(int ahead) => _tokens[Math.Min(_index + ahead, _tokens.Count - 1)];

    private CodeFile ParseFile()
    {
        var objects = new List<ObjectDeclaration>();
        var graphs = new List<GraphDeclaration>();
        var modules = new List<ModuleDeclaration>();
        var uis = new List<UiDeclaration>();
        SkipLineEnds();
        while (Current.Kind != TokenKind.End)
        {
            if (Current.IsKeyword("object"))
                objects.Add(ParseObject());
            else if (Current.IsKeyword("graph"))
                graphs.Add(ParseGraph());
            else if (Current.IsKeyword("module"))
                modules.Add(ParseModule());
            else if (AtUiBlock())
                uis.Add(ParseUi());
            else
                throw Error(Current, "expected 'object', 'graph', 'module' or 'ui'");
            EndStatement();
        }

        return new CodeFile(objects, graphs, modules, uis);
    }

    private ObjectDeclaration ParseObject()
    {
        var start = ExpectKeyword("object");
        var name = ParseName();
        var id = ParseOptionalId();
        var items = ParseBlock(ParseSlotItem, allowExternals: true);
        return new ObjectDeclaration(name, id, items, start.Position);
    }

    private List<SlotItem> ParseBlock(Func<bool, SlotItem> parseItem, bool allowExternals)
    {
        ExpectSymbol("{");
        var items = new List<SlotItem>();
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            items.Add(parseItem(allowExternals));
            EndStatement();
        }

        ExpectSymbol("}");
        return items;
    }

    private SlotItem ParseSlotItem(bool allowExternals)
    {
        var token = Current;
        if (AtUiBlock())
            return new UiSlotItem(ParseUi());
        if (token.IsKeyword("external"))
        {
            if (!allowExternals)
                throw Error(token, "an external is declared directly in the object block");
            return ParseExternal();
        }

        if (token.IsKeyword("slot"))
        {
            Advance();
            var name = ParseName();
            var id = ParseOptionalId();
            var items = Current.IsSymbol("{") ? ParseBlock(ParseSlotItem, allowExternals: false) : [];
            return new SlotDeclaration(name, id, items, token.Position);
        }

        if (token.IsKeyword("space"))
        {
            Advance();
            var spaceName = ParsePath();
            return new SpaceItem(spaceName, ParseOptionalId(), token.Position);
        }

        if (token.IsKeyword("var"))
        {
            Advance();
            var path = ParsePath();
            ExpectSymbol(":");
            var type = ParseType();
            Expression? value = null;
            if (Current.IsSymbol("="))
            {
                Advance();
                value = ParseExpressionItem();
            }

            return new VariableItem(path, type, value, ParseOptionalId(), token.Position);
        }

        if (token.IsKeyword("graph"))
            return ParseGraph();
        if (token.Kind != TokenKind.Identifier)
            throw Error(token, "expected a slot property, a component, 'slot', 'space', 'var' or 'graph'");
        if (PeekToken(1).IsSymbol("="))
        {
            Advance();
            Advance();
            return new PropertyItem(token.Text, ParseExpressionItem(), token.Position);
        }

        return ParseComponent();
    }

    private ComponentItem ParseComponent()
    {
        var type = ParseType();
        var id = ParseOptionalId();
        var members = Current.IsSymbol("{") ? ParseMemberBlock() : [];
        return new ComponentItem(type, id, members, type.Position);
    }

    private List<MemberAssignment> ParseMemberBlock()
    {
        ExpectSymbol("{");
        var members = new List<MemberAssignment>();
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            var name = Expect(TokenKind.Identifier);
            ExpectSymbol("=");
            SkipLineEnds();
            members.Add(new MemberAssignment(name.Text, ParseExpressionItem(), name.Position));
            EndStatement();
        }

        ExpectSymbol("}");
        return members;
    }

    private ExternalItem ParseExternal()
    {
        var start = ExpectKeyword("external");
        var id = Expect(TokenKind.Identifier).Text;
        ExpectSymbol(":");
        var type = ParseType();
        ExpectSymbol("=");
        var path = Expect(TokenKind.String).Text;
        var where = new List<MemberAssignment>();
        long? index = null;
        if (Current.IsKeyword("where"))
        {
            Advance();
            do
            {
                var member = Expect(TokenKind.Identifier);
                ExpectSymbol("=");
                where.Add(new MemberAssignment(member.Text, ParseExpressionItem(), member.Position));
            }
            while (TryAdvanceSymbol(","));
        }

        if (Current.IsKeyword("index"))
        {
            Advance();
            var number = Expect(TokenKind.Integer);
            var value = (decimal)number.Value!;
            if (value < 1 || value > long.MaxValue)
                throw Error(number, "an index counts from 1");
            index = (long)value;
        }

        return new ExternalItem(id, type, path, where, index, start.Position);
    }

    private GraphDeclaration ParseGraph()
    {
        var start = ExpectKeyword("graph");
        var name = ParseName();
        var id = ParseOptionalId();
        return new GraphDeclaration(name, id, ParseGraphBody(isModule: false), start.Position);
    }

    private ModuleDeclaration ParseModule()
    {
        var start = ExpectKeyword("module");
        var name = Expect(TokenKind.Identifier).Text;
        return new ModuleDeclaration(name, ParseGraphBody(isModule: true), start.Position);
    }

    private List<GraphItem> ParseGraphBody(bool isModule)
    {
        ExpectSymbol("{");
        var items = new List<GraphItem>();
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            items.Add(ParseGraphItem(isModule));
            EndStatement();
        }

        ExpectSymbol("}");
        return items;
    }

    private GraphItem ParseGraphItem(bool isModule)
    {
        var token = Current;
        switch (token.Kind == TokenKind.Keyword ? token.Text : "")
        {
            case "runs":
                Advance();
                return new RunsItem(ParseExpressionItem(), token.Position);
            case "in":
            {
                Advance();
                var name = Expect(TokenKind.Identifier).Text;
                ExpectSymbol(":");
                if (Current.IsKeyword("impulse"))
                {
                    Advance();
                    return new InputItem(name, null, null, false, token.Position);
                }

                var type = ParseType();
                if (!Current.IsSymbol("="))
                    return new InputItem(name, type, null, false, token.Position);
                Advance();
                if (Current.Is(TokenKind.Identifier, "unwired"))
                {
                    Advance();
                    return new InputItem(name, type, null, true, token.Position);
                }

                return new InputItem(name, type, ParseExpressionItem(), false, token.Position);
            }
            case "out":
            {
                if (!isModule)
                    throw Error(token, "'out' declares a module output; a graph has none");
                Advance();
                var name = Expect(TokenKind.Identifier).Text;
                ExpectSymbol(":");
                if (Current.IsKeyword("impulse"))
                {
                    Advance();
                    return new OutputItem(name, null, null, token.Position);
                }

                var type = ParseType();
                ExpectSymbol("=");
                SkipLineEnds();
                return new OutputItem(name, type, ParseExpressionItem(), token.Position);
            }
            case "let":
            {
                Advance();
                var name = Expect(TokenKind.Identifier).Text;
                ExpectSymbol("=");
                SkipLineEnds();
                return new LetItem(name, ParseExpressionItem(), token.Position);
            }
            case "when":
            {
                Advance();
                var entry = ParseExpressionItem();
                return new WhenItem(entry, ParseStepBlock(), token.Position);
            }
            case "drive":
            {
                Advance();
                if (ParsePrimary() is not ReferenceExpression target)
                    throw Error(token, "a drive target is a reference: drive @id.Member = ...");
                ExpectSymbol("=");
                SkipLineEnds();
                return new DriveItem(target, ParseExpressionItem(), token.Position);
            }
            default:
                throw Error(token, "expected 'runs', 'in', " + (isModule ? "'out', " : "") + "'let', 'when' or 'drive'");
        }
    }

    private List<Step> ParseStepBlock()
    {
        ExpectSymbol("{");
        var steps = new List<Step>();
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            steps.Add(ParseStep());
            EndStatement();
        }

        ExpectSymbol("}");
        return steps;
    }

    private Step ParseStep()
    {
        var token = Current;
        if (token.IsKeyword("if"))
            return ParseIf();
        if (token.IsKeyword("fire"))
        {
            Advance();
            var name = Expect(TokenKind.Identifier).Text;
            return new FireStep(name, ParseOptionalVia(), token.Position);
        }

        if (token.IsKeyword("emit"))
        {
            Advance();
            return new EmitStep(Expect(TokenKind.Identifier).Text, token.Position);
        }

        var expression = ParseExpressionItem();
        if (Current.IsSymbol(":="))
        {
            Advance();
            SkipLineEnds();
            return new WriteStep(expression, ParseExpressionItem(), token.Position);
        }

        if (expression is not CallExpression call)
            throw Error(token, "a step is a node, a write (:=), 'if', 'fire' or 'emit'");
        var via = ParseOptionalVia();
        var stepName = ParseOptionalId();
        var outputs = new List<OutputBlock>();
        if (Current.IsSymbol("{"))
        {
            Advance();
            SkipLineEnds();
            while (!Current.IsSymbol("}"))
            {
                var output = Expect(TokenKind.Identifier);
                outputs.Add(new OutputBlock(output.Text, ParseStepBlock(), output.Position));
                EndStatement();
            }

            ExpectSymbol("}");
        }

        return new NodeStep(call, via, stepName, outputs, token.Position);
    }

    private IfStep ParseIf()
    {
        var start = ExpectKeyword("if");
        var condition = ParseExpressionItem();
        var then = ParseStepBlock();
        if (!Current.IsKeyword("else"))
            return new IfStep(condition, then, null, start.Position);
        Advance();
        var otherwise = Current.IsKeyword("if") ? [ParseIf()] : ParseStepBlock();
        return new IfStep(condition, then, otherwise, start.Position);
    }

    private string? ParseOptionalVia()
    {
        if (!Current.IsKeyword("via"))
            return null;
        Advance();
        return Current.IsSymbol("*") ? Advance().Text : Expect(TokenKind.Identifier).Text;
    }

    private string? ParseOptionalId()
    {
        if (!Current.IsKeyword("as"))
            return null;
        Advance();
        return Expect(TokenKind.Identifier).Text;
    }

    private string ParseName() => ParseWord(TokenKind.Identifier, "expected a name");

    private string ParsePath() => ParseWord(TokenKind.Path, "expected a variable path");

    private string ParseWord(TokenKind bare, string expected)
    {
        var token = Current;
        if (token.Kind == bare || token.Kind == TokenKind.String)
        {
            Advance();
            return token.Text;
        }

        throw Error(token, expected);
    }

    private TypeName ParseType()
    {
        var name = Expect(TokenKind.Identifier);
        var text = name.Text;
        // a nested type is named through its declaring types: FieldDriveBase.Proxy<float3>
        while (Current.IsSymbol(".") && PeekToken(1).Kind == TokenKind.Identifier)
        {
            Advance();
            text += "." + Advance().Text;
        }

        var arguments = new List<TypeName>();
        if (Current.IsSymbol("<"))
        {
            Advance();
            do
                arguments.Add(ParseType());
            while (TryAdvanceSymbol(","));
            ExpectSymbol(">");
        }

        var nullable = TryAdvanceSymbol("?");
        return new TypeName(text, arguments, nullable, name.Position);
    }

    private Expression ParseExpressionItem() => ParseConditional();

    private Expression ParseConditional()
    {
        var condition = ParseBinary(0);
        if (!Current.IsSymbol("?"))
            return condition;
        Advance();
        SkipLineEnds();
        var whenTrue = ParseConditional();
        ExpectSymbol(":");
        SkipLineEnds();
        var whenFalse = ParseConditional();
        return new ConditionalExpression(condition, whenTrue, whenFalse, condition.Position);
    }

    private Expression ParseBinary(int level)
    {
        if (level == BinaryLevels.Length)
            return ParseUnary();
        var left = ParseBinary(level + 1);
        while (Current.Kind == TokenKind.Symbol && BinaryLevels[level].Contains(Current.Text))
        {
            var operatorToken = Advance();
            SkipLineEnds();
            var right = ParseBinary(level + 1);
            left = new BinaryExpression(operatorToken.Text, left, right, left.Position) { OperatorPosition = operatorToken.Position };
        }

        return left;
    }

    private Expression ParseUnary()
    {
        var token = Current;
        if (!token.IsSymbol("!") && !token.IsSymbol("-"))
            return ParsePostfix();
        Advance();
        var operand = ParseUnary();
        // A minus written on a number is part of the constant, not a negate node.
        if (token.Text == "-" && operand is LiteralExpression { Kind: LiteralKind.Integer or LiteralKind.Number } literal)
        {
            if (literal.Value is decimal below && below > -(decimal)long.MinValue)
                throw new SyntaxException(token.Position, $"-{below.ToString(System.Globalization.CultureInfo.InvariantCulture)} is below every integer type");
            // -0.0 is negative zero, -0 is not.
            object negated = literal.Value is decimal whole ? whole == 0 ? 0m : -whole : -(double)literal.Value!;
            return literal with { Value = negated, Position = token.Position };
        }

        return new UnaryExpression(token.Text, operand, token.Position);
    }

    private Expression ParsePostfix()
    {
        var expression = ParsePrimary();
        while (Current.IsSymbol("."))
        {
            Advance();
            var member = Expect(TokenKind.Identifier);
            expression = new MemberExpression(expression, member.Text, member.Position);
        }

        return expression;
    }

    private Expression ParsePrimary()
    {
        var token = Current;
        switch (token.Kind)
        {
            case TokenKind.Integer:
                Advance();
                return new LiteralExpression(LiteralKind.Integer, token.Value, token.Position);
            case TokenKind.Number:
                Advance();
                return new LiteralExpression(LiteralKind.Number, token.Value, token.Position);
            case TokenKind.String:
                Advance();
                return new LiteralExpression(LiteralKind.String, token.Value, token.Position);
            case TokenKind.Keyword when token.Text is "true" or "false":
                Advance();
                return new LiteralExpression(LiteralKind.Boolean, token.Text == "true", token.Position);
            case TokenKind.Keyword when token.Text == "null":
                Advance();
                return new LiteralExpression(LiteralKind.Null, null, token.Position);
            case TokenKind.Identifier:
                return ParseNameOrCall();
        }

        if (token.IsSymbol("@"))
        {
            Advance();
            var id = Expect(TokenKind.Identifier).Text;
            var members = new List<string>();
            int? listIndex = null;
            while (Current.IsSymbol(".") && (PeekToken(1).Kind == TokenKind.Identifier || PeekToken(1).IsKeyword("slot")))
            {
                Advance();
                members.Add(Advance().Text);
                if (members.Count == 1 && Current.IsSymbol("["))
                    listIndex = ParseListIndex();
            }

            return new ReferenceExpression(id, members, token.Position, listIndex);
        }

        if (token.IsSymbol("$"))
        {
            Advance();
            if (!Current.IsSymbol("("))
                return new VariableExpression(ParsePath(), null, token.Position);
            Advance();
            var path = ParsePath();
            ExpectSymbol(":");
            var type = ParseType();
            ExpectSymbol(")");
            return new VariableExpression(path, type, token.Position);
        }

        if (token.IsSymbol("("))
        {
            Advance();
            var inner = ParseExpressionItem();
            ExpectSymbol(")");
            return inner;
        }

        if (token.IsSymbol("{"))
            return ParseBlockValue();

        if (token.IsSymbol("["))
        {
            Advance();
            var items = new List<Expression>();
            if (!Current.IsSymbol("]"))
            {
                do
                    items.Add(ParseExpressionItem());
                while (TryAdvanceSymbol(",") && !Current.IsSymbol("]"));
            }

            ExpectSymbol("]");
            return new ListExpression(items, token.Position);
        }

        throw Error(token, "expected a value");
    }

    private BlockExpression ParseBlockValue()
    {
        var open = ExpectSymbol("{");
        var entries = new List<BlockEntry>();
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            var start = Current;
            Expression key = start.Kind == TokenKind.Identifier && (PeekToken(1).IsSymbol("=") || PeekToken(1).IsSymbol(":"))
                ? new NameExpression(Advance().Text, start.Position)
                : ParseUnary();
            bool isAssignment;
            if (TryAdvanceSymbol("="))
                isAssignment = true;
            else if (TryAdvanceSymbol(":"))
                isAssignment = false;
            else
                throw Error(Current, "expected '=' (a member) or ':' (a dictionary entry)");
            if (isAssignment && key is not NameExpression)
                throw Error(start, "a member set with '=' is named by a word");
            SkipLineEnds();
            entries.Add(new BlockEntry(key, isAssignment, ParseExpressionItem(), start.Position));
            TryAdvanceSymbol(",");
            SkipLineEnds();
        }

        ExpectSymbol("}");
        return new BlockExpression(entries, open.Position);
    }

    /// <summary>A less-than opens type arguments only when a matching greater-than and an open parenthesis follow.</summary>
    private Expression ParseNameOrCall()
    {
        var token = Current;
        if (token.Text == "typeof" && PeekToken(1).IsSymbol("("))
        {
            Advance();
            Advance();
            var type = ParseType();
            ExpectSymbol(")");
            return new TypeOfExpression(type, token.Position);
        }

        if (PeekToken(1).IsSymbol("<"))
        {
            var saved = _index;
            try
            {
                var type = ParseType();
                if (Current.IsSymbol("("))
                    return ParseCall(type);
            }
            catch (SyntaxException)
            {
            }

            _index = saved;
        }

        if (PeekToken(1).IsSymbol("("))
            return ParseCall(ParseType());
        Advance();
        return new NameExpression(token.Text, token.Position);
    }

    private CallExpression ParseCall(TypeName type)
    {
        ExpectSymbol("(");
        var arguments = new List<Argument>();
        if (!Current.IsSymbol(")"))
        {
            do
            {
                var position = Current.Position;
                string? name = null;
                if (Current.Kind == TokenKind.Identifier && PeekToken(1).IsSymbol("="))
                {
                    name = Advance().Text;
                    Advance();
                }

                arguments.Add(new Argument(name, ParseExpressionItem(), position));
            }
            while (TryAdvanceSymbol(",") && !Current.IsSymbol(")"));
        }

        ExpectSymbol(")");
        return new CallExpression(type, arguments, type.Position);
    }

    private void SkipLineEnds()
    {
        while (Current.Kind == TokenKind.LineEnd)
            _index++;
    }

    private void EndStatement()
    {
        if (Current.Kind == TokenKind.LineEnd)
        {
            SkipLineEnds();
            return;
        }

        if (Current.IsSymbol("}") || Current.Kind == TokenKind.End)
            return;
        throw Error(Current, "expected the end of the line");
    }

    private Token Advance() => _tokens[_index++];

    private bool TryAdvanceSymbol(string symbol)
    {
        if (!Current.IsSymbol(symbol))
            return false;
        _index++;
        return true;
    }

    /// <summary>The [N] of @id.List[N] names a field element, or leads on to a member.</summary>
    private int ParseListIndex()
    {
        ExpectSymbol("[");
        var number = Expect(TokenKind.Integer);
        if ((decimal)number.Value! > int.MaxValue)
            throw Error(number, "a list index is an int");
        ExpectSymbol("]");
        return (int)(decimal)number.Value!;
    }

    private Token Expect(TokenKind kind)
    {
        if (Current.Kind != kind)
        {
            var wanted = kind switch
            {
                TokenKind.Identifier => "a name",
                TokenKind.String => "a string",
                TokenKind.Integer => "an integer",
                TokenKind.End => "the end of the file",
                _ => kind.ToString(),
            };
            throw Error(Current, $"expected {wanted}");
        }

        return Advance();
    }

    private Token ExpectSymbol(string symbol)
    {
        if (!Current.IsSymbol(symbol))
            throw Error(Current, $"expected '{symbol}'");
        return Advance();
    }

    private Token ExpectKeyword(string keyword)
    {
        if (!Current.IsKeyword(keyword))
            throw Error(Current, $"expected '{keyword}'");
        return Advance();
    }

    private static SyntaxException Error(Token token, string message) => new(token.Position, $"{message}, found {token}");
}
