using Resonite.Code.Scripting;

namespace Resonite.Code.TypeScript.Syntax;

public sealed class TsParser
{
    private readonly List<TsToken> _tokens;
    private int _index;

    private TsParser(List<TsToken> tokens) => _tokens = tokens;

    public static ScriptProgram Parse(string source)
    {
        var parser = new TsParser(TsLexer.Tokenize(source));
        var statements = new List<ScriptStatement>();
        while (parser.Current.Kind != TsTokenKind.End)
            statements.Add(parser.ParseStatement());
        return new ScriptProgram(statements);
    }

    private TsToken Current => _tokens[_index];

    private TsToken PeekToken(int offset = 1) => _tokens[Math.Min(_index + offset, _tokens.Count - 1)];

    private TsToken Advance() => _tokens[_index++];

    private static ScriptSyntaxException Error(TsToken token, string message) => new(token.Position, $"{message}, found {token}");

    private TsToken Expect(string punctuator)
    {
        if (!Current.Is(punctuator))
            throw Error(Current, $"expected '{punctuator}'");
        return Advance();
    }

    private bool Accept(string punctuator)
    {
        if (!Current.Is(punctuator))
            return false;
        _index++;
        return true;
    }

    private string ExpectIdentifier(string what)
    {
        if (Current.Kind != TsTokenKind.Identifier)
            throw Error(Current, $"expected {what}");
        return Advance().Text;
    }

    private void EndStatement()
    {
        if (Accept(";") || Current.Is("}") || Current.Kind == TsTokenKind.End || Current.NewlineBefore)
            return;
        throw Error(Current, "expected ';' or a line break");
    }

    private ScriptStatement ParseStatement()
    {
        var comments = Current.Comments;
        var statement = ParseStatementCore();
        return comments.Count == 0 ? statement : statement with { Comments = comments };
    }

    private ScriptStatement ParseStatementCore()
    {
        var token = Current;
        var position = token.Position;
        if (token.Is("{"))
            return ParseBlock();
        if (token.Is(";"))
        {
            Advance();
            return new ScriptEmpty(position);
        }
        if (token.Kind != TsTokenKind.Identifier)
            return ParseExpressionStatement();

        switch (token.Text)
        {
            case "import" when !PeekToken().Is("(") && !PeekToken().Is("."):
                SkipImport();
                return new ScriptImport(position);
            case "export":
            {
                Advance();
                if (Current.IsWord("default") || Current.Is("*") || Current.Is("{"))
                    return Refuse(RefusalCodes.UnsupportedSyntax, "export of anything but a declaration", position);
                var declaration = ParseStatementCore();
                return declaration switch
                {
                    ScriptVariableStatement variable => variable with { Exported = true },
                    ScriptFunctionDeclaration function => function with { Exported = true },
                    _ => declaration,
                };
            }
            case "const" or "let" or "var" when PeekToken().Kind == TsTokenKind.Identifier || PeekToken().Is("{") || PeekToken().Is("["):
                return ParseVariableStatement(position);
            case "function":
                return ParseFunctionDeclaration(position, isAsync: false);
            case "async" when PeekToken().IsWord("function") && !PeekToken().NewlineBefore:
                Advance();
                return ParseFunctionDeclaration(position, isAsync: true);
            case "if":
                return ParseIf();
            case "for":
                return ParseFor();
            case "while":
                Advance();
                ParseParenthesized();
                ParseStatement();
                return new ScriptRefusedStatement(RefusalCodes.UnboundedLoop, "while", position);
            case "do":
                Advance();
                ParseStatement();
                if (!Current.IsWord("while"))
                    throw Error(Current, "expected 'while'");
                Advance();
                ParseParenthesized();
                Accept(";");
                return new ScriptRefusedStatement(RefusalCodes.UnboundedLoop, "do...while", position);
            case "try":
                Advance();
                ParseBlock();
                if (Current.IsWord("catch"))
                {
                    Advance();
                    if (Accept("("))
                    {
                        SkipBalancedUntil(")");
                        Expect(")");
                    }
                    ParseBlock();
                }
                if (Current.IsWord("finally"))
                {
                    Advance();
                    ParseBlock();
                }
                return new ScriptRefusedStatement(RefusalCodes.Exception, "try", position);
            case "throw":
                Advance();
                ParseExpression();
                EndStatement();
                return new ScriptRefusedStatement(RefusalCodes.Exception, "throw", position);
            case "return":
            {
                Advance();
                ScriptExpression? value = null;
                if (!Current.Is(";") && !Current.Is("}") && Current.Kind != TsTokenKind.End && !Current.NewlineBefore)
                    value = ParseExpression();
                EndStatement();
                return new ScriptReturn(value, position);
            }
            case "break" or "continue":
                Advance();
                if (Current.Kind == TsTokenKind.Identifier && !Current.NewlineBefore)
                    Advance();
                EndStatement();
                return Refuse(RefusalCodes.UnsupportedSyntax, token.Text, position);
            case "switch":
                Advance();
                ParseParenthesized();
                SkipBraces();
                return Refuse(RefusalCodes.UnsupportedSyntax, "switch", position);
            case "class" or "abstract" when token.Text == "class" || PeekToken().IsWord("class"):
                while (!Current.Is("{"))
                {
                    if (Current.Kind == TsTokenKind.End)
                        throw Error(Current, "expected '{'");
                    Advance();
                }
                SkipBraces();
                return Refuse(RefusalCodes.UnsupportedSyntax, "class", position);
            case "interface" or "type" or "enum" or "namespace" or "declare" when PeekToken().Kind == TsTokenKind.Identifier && !PeekToken().NewlineBefore:
                SkipDeclaration();
                return Refuse(RefusalCodes.UnsupportedSyntax, token.Text + " declaration", position);
            case "with" or "debugger" or "label":
                return Refuse(RefusalCodes.UnsupportedSyntax, token.Text, position);
        }

        if (PeekToken().Is(":") && token.Kind == TsTokenKind.Identifier)
        {
            Advance();
            Advance();
            ParseStatement();
            return Refuse(RefusalCodes.UnsupportedSyntax, "labelled statement", position);
        }
        return ParseExpressionStatement();
    }

    private static ScriptRefusedStatement Refuse(string code, string construct, ScriptPosition position) => new(code, construct, position);

    private ScriptStatement ParseExpressionStatement()
    {
        var position = Current.Position;
        var expression = ParseExpression();
        EndStatement();
        return new ScriptExpressionStatement(expression, position);
    }

    private ScriptBlock ParseBlock()
    {
        var open = Expect("{");
        var statements = new List<ScriptStatement>();
        while (!Current.Is("}"))
        {
            if (Current.Kind == TsTokenKind.End)
                throw Error(Current, "expected '}'");
            statements.Add(ParseStatement());
        }
        Advance();
        return new ScriptBlock(statements, open.Position);
    }

    private ScriptExpression ParseParenthesized()
    {
        Expect("(");
        var value = ParseExpression();
        Expect(")");
        return value;
    }

    private void SkipImport()
    {
        Advance();
        while (Current.Kind != TsTokenKind.String)
        {
            if (Current.Kind == TsTokenKind.End || Current.Is(";"))
                throw Error(Current, "expected the module an import reads from");
            Advance();
        }
        Advance();
        EndStatement();
    }

    private void SkipBraces()
    {
        Expect("{");
        SkipBalancedUntil("}");
        Expect("}");
    }

    private void SkipBalancedUntil(string close)
    {
        int depth = 0;
        while (true)
        {
            var token = Current;
            if (token.Kind == TsTokenKind.End)
                throw Error(token, $"expected '{close}'");
            if (depth == 0 && token.Is(close))
                return;
            if (token.Is("{") || token.Is("(") || token.Is("["))
                depth++;
            else if (token.Is("}") || token.Is(")") || token.Is("]"))
                depth--;
            Advance();
        }
    }

    private void SkipDeclaration()
    {
        while (true)
        {
            var token = Current;
            if (token.Kind == TsTokenKind.End)
                return;
            if (token.Is("{"))
            {
                SkipBraces();
                if (!Current.Is("|") && !Current.Is("&") && !Current.Is("["))
                {
                    Accept(";");
                    return;
                }
                continue;
            }
            if (token.Is("(") || token.Is("["))
            {
                Advance();
                SkipBalancedUntil(token.Is("(") ? ")" : "]");
                Advance();
                continue;
            }
            if (token.Is(";"))
            {
                Advance();
                return;
            }
            Advance();
            if (Current.NewlineBefore && !Current.Is("|") && !Current.Is("&") && !Current.Is("{") && !Current.Is("=") && !token.Is("=") && !token.Is("|") && !token.Is("&"))
                return;
        }
    }

    private ScriptVariableStatement ParseVariableStatement(ScriptPosition position)
    {
        var kind = Advance().Text;
        var declarators = new List<ScriptDeclarator>();
        do
        {
            var start = Current.Position;
            if (Current.Is("{") || Current.Is("["))
            {
                var open = Advance().Text;
                SkipBalancedUntil(open == "{" ? "}" : "]");
                Advance();
                ScriptExpression? patternValue = null;
                if (Accept("="))
                    patternValue = ParseAssignment();
                declarators.Add(new ScriptDeclarator(null, null, patternValue, start, open == "{" ? "object destructuring" : "array destructuring"));
                continue;
            }
            var name = ExpectIdentifier("a name");
            ScriptType? type = null;
            if (Accept(":"))
                type = ParseType();
            ScriptExpression? value = null;
            if (Accept("="))
                value = ParseAssignment();
            declarators.Add(new ScriptDeclarator(name, type, value, start));
        }
        while (Accept(","));
        EndStatement();
        return new ScriptVariableStatement(kind, declarators, false, position);
    }

    private ScriptFunctionDeclaration ParseFunctionDeclaration(ScriptPosition position, bool isAsync)
    {
        Advance();
        bool generator = Accept("*");
        var name = ExpectIdentifier("a function name");
        bool typeParameters = false;
        if (Current.Is("<"))
        {
            typeParameters = true;
            Advance();
            SkipBalancedUntil(">");
            Advance();
        }
        var parameters = ParseParameters();
        ScriptType? returnType = null;
        if (Accept(":"))
            returnType = ParseType();
        var body = ParseBlock();
        return new ScriptFunctionDeclaration(name, parameters, returnType, body, isAsync, generator, typeParameters, false, position);
    }

    private List<ScriptParameter> ParseParameters()
    {
        Expect("(");
        var parameters = new List<ScriptParameter>();
        while (!Current.Is(")"))
        {
            var start = Current.Position;
            bool rest = Accept("...");
            string name;
            if (Current.Is("{") || Current.Is("["))
            {
                var open = Advance().Text;
                SkipBalancedUntil(open == "{" ? "}" : "]");
                Advance();
                name = "";
            }
            else
            {
                name = ExpectIdentifier("a parameter name");
            }
            bool optional = Accept("?");
            ScriptType? type = null;
            if (Accept(":"))
                type = ParseType();
            ScriptExpression? defaultValue = null;
            if (Accept("="))
                defaultValue = ParseAssignment();
            parameters.Add(new ScriptParameter(name, type, defaultValue, optional, rest, start));
            if (!Accept(","))
                break;
        }
        Expect(")");
        return parameters;
    }

    private ScriptStatement ParseIf()
    {
        var position = Advance().Position;
        var condition = ParseParenthesized();
        var then = ParseStatement();
        ScriptStatement? otherwise = null;
        if (Current.IsWord("else"))
        {
            Advance();
            otherwise = ParseStatement();
        }
        return new ScriptIf(condition, then, otherwise, position);
    }

    private ScriptStatement ParseFor()
    {
        var position = Advance().Position;
        if (Current.IsWord("await"))
            Advance();
        Expect("(");
        ScriptStatement? initializer = null;
        if (!Current.Is(";"))
        {
            var start = Current.Position;
            if ((Current.IsWord("const") || Current.IsWord("let") || Current.IsWord("var")) && (PeekToken().Kind == TsTokenKind.Identifier || PeekToken().Is("[") || PeekToken().Is("{")))
            {
                var kind = Advance().Text;
                if (Current.Is("[") || Current.Is("{"))
                {
                    var open = Advance().Text;
                    SkipBalancedUntil(open == "{" ? "}" : "]");
                    Advance();
                }
                else
                {
                    Advance();
                }
                if (Current.IsWord("of") || Current.IsWord("in"))
                    return SkipForEach(position);
                _index = _tokens.FindIndex(token => token.Position == start);
                initializer = ParseForDeclaration(start, kind);
            }
            else
            {
                ParseUnaryOrHigher();
                if (Current.IsWord("of") || Current.IsWord("in"))
                    return SkipForEach(position);
                _index = _tokens.FindIndex(token => token.Position == start);
                initializer = new ScriptExpressionStatement(ParseExpression(), start);
            }
        }
        Expect(";");
        var condition = Current.Is(";") ? null : ParseExpression();
        Expect(";");
        var update = Current.Is(")") ? null : ParseExpression();
        Expect(")");
        var body = ParseStatement();
        return new ScriptFor(initializer, condition, update, body, position);
    }

    private ScriptVariableStatement ParseForDeclaration(ScriptPosition position, string kind)
    {
        Advance();
        var declarators = new List<ScriptDeclarator>();
        do
        {
            var start = Current.Position;
            var name = ExpectIdentifier("a name");
            ScriptType? type = null;
            if (Accept(":"))
                type = ParseType();
            ScriptExpression? value = null;
            if (Accept("="))
                value = ParseAssignment(allowIn: false);
            declarators.Add(new ScriptDeclarator(name, type, value, start));
        }
        while (Accept(","));
        return new ScriptVariableStatement(kind, declarators, false, position);
    }

    private ScriptStatement SkipForEach(ScriptPosition position)
    {
        var form = Advance().Text;
        ParseExpression();
        Expect(")");
        ParseStatement();
        return new ScriptRefusedStatement(RefusalCodes.UnboundedLoop, "for..." + form, position);
    }

    private ScriptType ParseType()
    {
        var position = Current.Position;
        Accept("|");
        var options = new List<ScriptType> { ParseArrayType() };
        while (Accept("|"))
            options.Add(ParseArrayType());
        if (Current.Is("&"))
        {
            while (Accept("&"))
                ParseArrayType();
            return new ScriptUnsupportedType("intersection type", position);
        }
        return options.Count == 1 ? options[0] : new ScriptUnionType(options, position);
    }

    private ScriptType ParseArrayType()
    {
        var type = ParsePrimaryType();
        while (Current.Is("[") && PeekToken().Is("]") && !Current.NewlineBefore)
        {
            Advance();
            Advance();
            type = new ScriptArrayType(type, type.Position);
        }
        return type;
    }

    private ScriptType ParsePrimaryType()
    {
        var token = Current;
        if (token.Is("{"))
        {
            Advance();
            var members = new List<ScriptTypeMember>();
            while (!Current.Is("}"))
            {
                var start = Current.Position;
                var memberName = Current.Kind == TsTokenKind.String ? Advance().Value! : ExpectIdentifier("a member name");
                Expect(":");
                members.Add(new ScriptTypeMember(memberName, ParseType(), start));
                if (!Accept(";") && !Accept(","))
                {
                    if (!Current.Is("}") && !Current.NewlineBefore)
                        throw Error(Current, "expected ';' between members");
                }
            }
            Advance();
            return new ScriptObjectType(members, token.Position);
        }
        if (token.Is("("))
        {
            int start = _index;
            Advance();
            SkipBalancedUntil(")");
            Advance();
            if (Current.Is("=>"))
            {
                Advance();
                ParseType();
                return new ScriptUnsupportedType("function type", token.Position);
            }
            _index = start + 1;
            var inner = ParseType();
            Expect(")");
            return inner;
        }
        if (token.Is("["))
        {
            Advance();
            SkipBalancedUntil("]");
            Advance();
            return new ScriptUnsupportedType("tuple type", token.Position);
        }
        if (token.Kind is TsTokenKind.String or TsTokenKind.Number or TsTokenKind.Template)
        {
            Advance();
            return new ScriptUnsupportedType("literal type", token.Position);
        }
        if (token.Kind != TsTokenKind.Identifier)
            throw Error(token, "expected a type");
        Advance();
        var name = token.Text;
        while (Current.Is(".") && PeekToken().Kind == TsTokenKind.Identifier)
        {
            Advance();
            name += "." + Advance().Text;
        }
        var arguments = new List<ScriptType>();
        if (Current.Is("<") && !Current.NewlineBefore)
            arguments = ParseTypeArguments();
        return new ScriptNamedType(name, arguments, token.Position);
    }

    private List<ScriptType> ParseTypeArguments()
    {
        Expect("<");
        var arguments = new List<ScriptType>();
        while (true)
        {
            arguments.Add(ParseType());
            if (!Accept(","))
                break;
        }
        Expect(">");
        return arguments;
    }

    // A '<' that does not open type arguments is a comparison, so a failed try consumes nothing.
    private List<ScriptType>? TryParseTypeArguments(bool requireCall)
    {
        if (!Current.Is("<"))
            return null;
        int start = _index;
        try
        {
            var arguments = ParseTypeArguments();
            var next = Current;
            if (next.Is("(") || (!requireCall && (next.Is(")") || next.Is(",") || next.Is(";") || next.Is("]") || next.Is("}") || next.Is(".")
                || next.Kind == TsTokenKind.End || next.NewlineBefore)))
                return arguments;
        }
        catch (ScriptSyntaxException)
        {
        }
        _index = start;
        return null;
    }

    private ScriptExpression ParseExpression()
    {
        var value = ParseAssignment();
        if (Current.Is(","))
        {
            var position = Current.Position;
            while (Accept(","))
                ParseAssignment();
            return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "comma operator", position);
        }
        return value;
    }

    private static readonly HashSet<string> AssignmentOperators =
        ["=", "+=", "-=", "*=", "/=", "%=", "**=", "&=", "|=", "^=", "<<=", "&&=", "||=", "??="];

    private ScriptExpression ParseAssignment(bool allowIn = true)
    {
        var arrow = TryParseArrow();
        if (arrow is not null)
            return arrow;
        var start = Current.Position;
        var target = ParseConditional(allowIn);
        if (Current.Kind == TsTokenKind.Punctuator && AssignmentOperators.Contains(Current.Text))
        {
            var op = Advance().Text;
            return new ScriptAssignment(op, target, ParseAssignment(allowIn), start);
        }
        if (ShiftAssignmentLength() is var length and > 0)
        {
            _index += length;
            ParseAssignment(allowIn);
            return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "shift assignment", start);
        }
        return target;
    }

    private ScriptExpression? TryParseArrow()
    {
        var start = Current;
        bool isAsync = false;
        int saved = _index;
        if (start.IsWord("async") && !PeekToken().NewlineBefore && (PeekToken().Is("(") || PeekToken().Kind == TsTokenKind.Identifier))
        {
            isAsync = true;
            Advance();
        }
        if (Current.Kind == TsTokenKind.Identifier && PeekToken().Is("=>"))
        {
            var parameter = Advance();
            Advance();
            return FinishArrow([new ScriptParameter(parameter.Text, null, null, false, false, parameter.Position)], isAsync, start.Position);
        }
        if (Current.Is("("))
        {
            int open = _index;
            Advance();
            int depth = 0;
            while (Current.Kind != TsTokenKind.End && !(depth == 0 && Current.Is(")")))
            {
                if (Current.Is("(") || Current.Is("[") || Current.Is("{"))
                    depth++;
                else if (Current.Is(")") || Current.Is("]") || Current.Is("}"))
                    depth--;
                Advance();
            }
            if (Current.Is(")"))
            {
                Advance();
                bool isArrow = Current.Is("=>");
                if (Current.Is(":"))
                {
                    // A ':' after ')' is a return type only when '=>' follows.
                    int typeStart = _index;
                    Advance();
                    try
                    {
                        ParseType();
                        isArrow = Current.Is("=>");
                    }
                    catch (ScriptSyntaxException)
                    {
                    }
                    _index = typeStart;
                }
                if (isArrow)
                {
                    _index = open;
                    var parameters = ParseParameters();
                    if (Accept(":"))
                        ParseType();
                    Expect("=>");
                    return FinishArrow(parameters, isAsync, start.Position);
                }
            }
        }
        _index = saved;
        return null;
    }

    private ScriptFunctionExpression FinishArrow(List<ScriptParameter> parameters, bool isAsync, ScriptPosition position)
    {
        if (Current.Is("{"))
            return new ScriptFunctionExpression(parameters, ParseBlock(), null, true, isAsync, position);
        return new ScriptFunctionExpression(parameters, null, ParseAssignment(), true, isAsync, position);
    }

    private ScriptExpression ParseConditional(bool allowIn)
    {
        var condition = ParseBinary(0, allowIn);
        if (!Current.Is("?"))
            return condition;
        Advance();
        var whenTrue = ParseAssignment();
        Expect(":");
        var whenFalse = ParseAssignment(allowIn);
        return new ScriptConditional(condition, whenTrue, whenFalse, condition.Position);
    }

    // "as" and "satisfies" bind like the relational operators, as in TypeScript.
    private static readonly string[][] BinaryLevels =
    [
        ["??"],
        ["||"],
        ["&&"],
        ["|"],
        ["^"],
        ["&"],
        ["==", "!=", "===", "!=="],
        ["<", ">", "<=", ">=", "instanceof", "in", "as", "satisfies"],
        ["<<", ">>", ">>>"],
        ["+", "-"],
        ["*", "/", "%"],
    ];

    private static bool Adjacent(TsToken first, TsToken second) =>
        first.Position.Line == second.Position.Line && first.Position.Column + first.Text.Length == second.Position.Column;

    // ">>=" and ">>>=" arrive as '>' tokens followed by ">=".
    private int ShiftAssignmentLength()
    {
        for (var length = 1; length <= 2; length++)
        {
            if (!PeekToken(length - 1).Is(">") || !Adjacent(PeekToken(length - 1), PeekToken(length)))
                return 0;
            if (PeekToken(length).Is(">="))
                return length + 1;
        }

        return 0;
    }

    private string? BinaryOperatorAt(int level, bool allowIn)
    {
        var token = Current;
        if (level is 7 or 8 && ShiftAssignmentLength() > 0)
            return null;
        // '>' tokens written together are a shift.
        if (level == 8 && token.Is(">") && PeekToken().Is(">") && Adjacent(token, PeekToken()))
            return PeekToken(2).Is(">") && Adjacent(PeekToken(), PeekToken(2)) ? ">>>" : ">>";
        if (level == 7 && token.Is(">") && PeekToken().Is(">") && Adjacent(token, PeekToken()))
            return null;
        var text = token.Kind is TsTokenKind.Punctuator or TsTokenKind.Identifier ? token.Text : null;
        if (text is null || !BinaryLevels[level].Contains(text))
            return null;
        if (token.Kind == TsTokenKind.Identifier && (text == "in" && !allowIn || token.NewlineBefore && text is "as" or "satisfies"))
            return null;
        return text;
    }

    private ScriptExpression ParseBinary(int level, bool allowIn)
    {
        if (level == BinaryLevels.Length)
            return ParseExponent();
        var left = ParseBinary(level + 1, allowIn);
        while (true)
        {
            var op = BinaryOperatorAt(level, allowIn);
            if (op is null)
                return left;
            var token = Current;
            for (int consumed = 0; consumed < (op is ">>" ? 2 : op is ">>>" ? 3 : 1); consumed++)
                Advance();
            if (op is "as" or "satisfies")
            {
                var type = ParseType();
                left = op == "as" ? new ScriptAs(left, type, token.Position) : left;
                continue;
            }
            left = new ScriptBinary(op, left, ParseBinary(level + 1, allowIn), token.Position);
        }
    }

    private ScriptExpression ParseExponent()
    {
        var left = ParseUnaryOrHigher();
        if (!Current.Is("**"))
            return left;
        var token = Advance();
        return new ScriptBinary("**", left, ParseExponent(), token.Position);
    }

    private ScriptExpression ParseUnaryOrHigher()
    {
        var token = Current;
        if (token.Kind == TsTokenKind.Punctuator && token.Text is "!" or "-" or "+" or "~" or "++" or "--")
        {
            Advance();
            return new ScriptUnary(token.Text, ParseUnaryOrHigher(), true, token.Position);
        }
        if (token.Is("<"))
            throw Error(token, "an angle-bracket type assertion is not read; write 'value as Type'");
        if (token.Kind == TsTokenKind.Identifier && !PeekToken().Is("=>") && !PeekToken().Is(")") && !PeekToken().Is(",") && !PeekToken().Is(";"))
        {
            switch (token.Text)
            {
                case "typeof":
                    Advance();
                    return new ScriptTypeOf(ParseUnaryOrHigher(), token.Position);
                case "void" or "delete":
                    Advance();
                    ParseUnaryOrHigher();
                    return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, token.Text, token.Position);
                case "await":
                    Advance();
                    ParseUnaryOrHigher();
                    return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "await", token.Position);
            }
        }
        var value = ParsePostfix();
        if (Current.Kind == TsTokenKind.Punctuator && Current.Text is "++" or "--" && !Current.NewlineBefore)
        {
            var op = Advance();
            return new ScriptUnary(op.Text, value, false, op.Position);
        }
        return value;
    }

    private ScriptExpression ParsePostfix()
    {
        var value = ParsePrimary();
        while (true)
        {
            var token = Current;
            if (token.Is(".") || token.Is("?."))
            {
                Advance();
                if (token.Is("?.") && (Current.Is("(") || Current.Is("[")))
                    return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "optional call", token.Position);
                if (Current.Is("#"))
                    Advance();
                var name = Current;
                if (name.Kind != TsTokenKind.Identifier)
                    throw Error(name, "expected a member name");
                Advance();
                value = new ScriptMember(value, name.Text, token.Is("?."), name.Position);
                var typeArguments = TryParseTypeArguments(requireCall: false);
                if (typeArguments is not null)
                    value = Current.Is("(") ? ParseCall(value, typeArguments) : new ScriptInstantiation(value, typeArguments, value.Position);
            }
            else if (token.Is("[") && !token.NewlineBefore)
            {
                Advance();
                var key = ParseExpression();
                Expect("]");
                value = new ScriptIndex(value, key, token.Position);
            }
            else if (token.Is("("))
            {
                value = ParseCall(value, []);
            }
            else if (token.Is("!") && !token.NewlineBefore && !PeekToken().Is("=") )
            {
                Advance();
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "non-null assertion", token.Position);
            }
            else if (token.Kind == TsTokenKind.Template && !token.NewlineBefore)
            {
                Advance();
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "tagged template", token.Position);
            }
            else
            {
                return value;
            }
        }
    }

    private ScriptCall ParseCall(ScriptExpression callee, IReadOnlyList<ScriptType> typeArguments) =>
        new(callee, typeArguments, ParseArguments(), false, callee.Position);

    private List<ScriptExpression> ParseArguments()
    {
        Expect("(");
        var arguments = new List<ScriptExpression>();
        while (!Current.Is(")"))
        {
            if (Current.Is("..."))
            {
                var spread = Advance();
                arguments.Add(new ScriptSpread(ParseAssignment(), spread.Position));
            }
            else
            {
                arguments.Add(ParseAssignment());
            }
            if (!Accept(","))
                break;
        }
        Expect(")");
        return arguments;
    }

    private ScriptExpression ParsePrimary()
    {
        var token = Current;
        switch (token.Kind)
        {
            case TsTokenKind.Number:
                Advance();
                return new ScriptNumber(token.Text, token.Position);
            case TsTokenKind.String:
                Advance();
                return new ScriptString(token.Value!, token.Position);
            case TsTokenKind.Template:
                Advance();
                return new ScriptTemplate(token.Value!, token.TemplateHasSubstitution, token.Position);
            case TsTokenKind.End:
                throw Error(token, "expected an expression");
        }

        if (token.Is("("))
        {
            Advance();
            var inner = ParseExpression();
            Expect(")");
            return new ScriptParenthesized(inner, token.Position);
        }
        if (token.Is("["))
        {
            Advance();
            var items = new List<ScriptExpression>();
            while (!Current.Is("]"))
            {
                if (Current.Is(","))
                    throw Error(Current, "an array hole is not read");
                var itemPosition = Current.Position;
                items.Add(Current.Is("...") ? new ScriptSpread(ParseSpreadValue(), itemPosition) : ParseAssignment());
                if (!Accept(","))
                    break;
            }
            Expect("]");
            return new ScriptArray(items, token.Position);
        }
        if (token.Is("{"))
            return ParseObjectLiteral();
        if (token.Kind != TsTokenKind.Identifier)
            throw Error(token, "expected an expression");

        switch (token.Text)
        {
            case "true" or "false" or "null" or "undefined":
                Advance();
                return new ScriptKeywordLiteral(token.Text, token.Position);
            case "this" or "super":
                Advance();
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, token.Text, token.Position);
            case "function":
            {
                Advance();
                Accept("*");
                if (Current.Kind == TsTokenKind.Identifier)
                    Advance();
                var parameters = ParseParameters();
                if (Accept(":"))
                    ParseType();
                return new ScriptFunctionExpression(parameters, ParseBlock(), null, false, false, token.Position);
            }
            case "class":
                while (!Current.Is("{") && Current.Kind != TsTokenKind.End)
                    Advance();
                SkipBraces();
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "class", token.Position);
            case "new":
            {
                Advance();
                if (Current.Is("."))
                    throw Error(Current, "new.target is not read");
                var callee = ParseNewCallee();
                var typeArguments = TryParseTypeArguments(requireCall: false) ?? [];
                List<ScriptExpression>? arguments = Current.Is("(") ? ParseArguments() : null;
                return new ScriptNew(callee, typeArguments, arguments, token.Position);
            }
            case "yield":
                Advance();
                return new ScriptRefusedExpression(RefusalCodes.UnsupportedSyntax, "yield", token.Position);
        }

        Advance();
        ScriptExpression identifier = new ScriptIdentifier(token.Text, token.Position);
        var generic = TryParseTypeArguments(requireCall: false);
        if (generic is null)
            return identifier;
        return Current.Is("(") ? ParseCall(identifier, generic) : new ScriptInstantiation(identifier, generic, token.Position);
    }

    private ScriptExpression ParseSpreadValue()
    {
        Advance();
        return ParseAssignment();
    }

    private ScriptExpression ParseNewCallee()
    {
        var token = Current;
        if (token.Kind != TsTokenKind.Identifier)
            throw Error(token, "expected a type after 'new'");
        Advance();
        ScriptExpression callee = new ScriptIdentifier(token.Text, token.Position);
        while (Current.Is("."))
        {
            Advance();
            var member = Current;
            callee = new ScriptMember(callee, ExpectIdentifier("a member name"), false, member.Position);
        }
        return callee;
    }

    private ScriptObject ParseObjectLiteral()
    {
        var open = Expect("{");
        var properties = new List<ScriptProperty>();
        while (!Current.Is("}"))
        {
            var token = Current;
            if (Accept("..."))
            {
                properties.Add(new ScriptProperty(ScriptPropertyKind.Spread, null, null, ParseAssignment(), token.Position));
            }
            else if (token.Is("["))
            {
                Advance();
                var key = ParseAssignment();
                Expect("]");
                ScriptExpression? value = null;
                if (Current.Is("("))
                {
                    ParseParameters();
                    ParseBlock();
                }
                else
                {
                    Expect(":");
                    value = ParseAssignment();
                }
                properties.Add(new ScriptProperty(ScriptPropertyKind.Computed, null, key, value, token.Position));
            }
            else
            {
                string key = token.Kind switch
                {
                    TsTokenKind.Identifier => token.Text,
                    TsTokenKind.String => token.Value!,
                    TsTokenKind.Number => token.Text,
                    _ => throw Error(token, "expected a property name"),
                };
                Advance();
                if ((key is "get" or "set" or "async") && token.Kind == TsTokenKind.Identifier && Current.Kind is TsTokenKind.Identifier or TsTokenKind.String)
                {
                    Advance();
                    ParseParameters();
                    if (Accept(":"))
                        ParseType();
                    ParseBlock();
                    properties.Add(new ScriptProperty(ScriptPropertyKind.Method, key, null, null, token.Position));
                }
                else if (Current.Is("("))
                {
                    ParseParameters();
                    if (Accept(":"))
                        ParseType();
                    ParseBlock();
                    properties.Add(new ScriptProperty(ScriptPropertyKind.Method, key, null, null, token.Position));
                }
                else if (Accept(":"))
                {
                    properties.Add(new ScriptProperty(ScriptPropertyKind.Value, key, null, ParseAssignment(), token.Position));
                }
                else if (token.Kind == TsTokenKind.Identifier)
                {
                    properties.Add(new ScriptProperty(ScriptPropertyKind.Shorthand, key, null, new ScriptIdentifier(key, token.Position), token.Position));
                }
                else
                {
                    throw Error(Current, "expected ':'");
                }
            }
            if (!Accept(","))
                break;
        }
        Expect("}");
        return new ScriptObject(properties, open.Position);
    }
}
