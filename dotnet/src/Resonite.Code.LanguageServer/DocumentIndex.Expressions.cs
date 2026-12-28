using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

public sealed partial class DocumentIndex
{
    private OutlineSymbol? Expression(List<Token> statement, int start, int end, Block block)
    {
        var groups = new Stack<Group?>();
        Group? lastClosed = null;
        for (var index = start; index < end; index++)
        {
            var token = statement[index];
            var previous = index > start ? statement[index - 1] : null;
            switch (token.Kind)
            {
                case TokenKind.Keyword:
                    Keyword(token);
                    if (token.Text is "true" or "false")
                        literals.Add(new LiteralSpan(source.Span(token), "bool"));
                    if (token.IsKeyword("as") && index + 1 < end && statement[index + 1].Kind == TokenKind.Identifier)
                        index++;
                    continue;
                case TokenKind.String:
                    if (previous is not null && previous.IsSymbol("$"))
                    {
                        VariablePath(token, false);
                        continue;
                    }

                    Semantic(source.Span(token), SemanticKind.String, false);
                    literals.Add(new LiteralSpan(source.Span(token), "string"));
                    continue;
                case TokenKind.Integer:
                case TokenKind.Number:
                    Semantic(source.Span(token), SemanticKind.Number, false);
                    var shape = token.Kind == TokenKind.Integer ? "int" : "float";
                    literals.Add(new LiteralSpan(source.Span(token), groups.Count > 0 && groups.Peek() is { ElementType: { } element } ? element : shape));
                    continue;
                case TokenKind.Path:
                    VariablePath(token, false);
                    continue;
                case TokenKind.Symbol:
                    if (token.IsSymbol("(") || token.IsSymbol("["))
                    {
                        groups.Push(null);
                        continue;
                    }

                    if (token.IsSymbol(")") || token.IsSymbol("]"))
                    {
                        lastClosed = groups.Count > 0 ? groups.Pop() : null;
                        continue;
                    }

                    if (token.IsSymbol("@") && index + 1 < end && statement[index + 1].Kind == TokenKind.Identifier)
                    {
                        Semantic(source.Span(token), SemanticKind.Operator, false);
                        var name = statement[++index];
                        var semanticIndex = Semantic(source.Span(name), SemanticKind.Variable, false);
                        pending.Add(new PendingName(name.Text, source.Span(name), true, block.ObjectScope, block.GraphScope, semanticIndex));
                        continue;
                    }

                    if (token.IsSymbol("$") && index + 2 < end && statement[index + 1].IsSymbol("(") && statement[index + 2].Kind is TokenKind.Path or TokenKind.String)
                    {
                        VariablePath(statement[index + 2], false);
                        var close = IndexOf(statement, ")", index + 3, end);
                        var colon = IndexOf(statement, ":", index + 3, close < 0 ? end : close);
                        if (colon >= 0)
                            TypeAt(statement, colon + 1, close < 0 ? end : close);
                        index = close < 0 ? end : close;
                        continue;
                    }

                    if (token.IsSymbol(".") && index + 1 < end && statement[index + 1].Kind == TokenKind.Identifier)
                    {
                        var member = statement[++index];
                        Semantic(source.Span(member), SemanticKind.Property, false);
                        if (previous is not null && previous.IsSymbol(")") && lastClosed?.Call is { } called)
                            moduleUses.Add(new ModuleUse(called, member.Text, source.Span(member)));
                        continue;
                    }

                    if (OperatorSymbols.Contains(token.Text))
                        Operator(token);
                    continue;
                case TokenKind.Identifier:
                    var next = index + 1 < end ? statement[index + 1] : null;
                    if (next is not null && (next.IsSymbol("(") || next.IsSymbol("<") && GenericCallEnd(statement, index + 1, end) >= 0))
                    {
                        index = Call(statement, index, end, block, groups);
                        continue;
                    }

                    if (next is not null && next.IsSymbol("=") && groups.Count > 0)
                    {
                        Semantic(source.Span(token), SemanticKind.Parameter, false);
                        if (groups.Peek() is { Call: { } call, ValueConstructor: false })
                            moduleUses.Add(new ModuleUse(call, token.Text, source.Span(token)));
                        continue;
                    }

                    if (block.InGraph)
                    {
                        PendingBare(token, block);
                        continue;
                    }

                    Semantic(source.Span(token), SemanticKind.EnumMember, false);
                    continue;
            }
        }

        return null;
    }

    // Returns the index of the call's opening parenthesis.
    private int Call(List<Token> statement, int at, int end, Block block, Stack<Group?> groups)
    {
        var name = statement[at];
        var open = statement[at + 1].IsSymbol("<") ? GenericCallEnd(statement, at + 1, end) : at + 1;
        var arguments = new List<string>();
        if (open > at + 1)
            arguments = TypeArguments(statement, at + 1, open);
        var span = source.Span(name);
        var element = TypeColors.ConstructorElement(name.Text);
        if (element is not null || TypeColors.IsPlainValueType(name.Text))
        {
            Semantic(span, SemanticKind.Type, false);
            types.Add(new TypeSpan(span, name.Text, 0, false));
        }
        else
        {
            Semantic(span, SemanticKind.Function, false);
            if (arguments.Count == 0)
                moduleUses.Add(new ModuleUse(name.Text, null, span));
        }

        groups.Push(new Group(name.Text, element is not null, element));
        return open;
    }

    // Index of the `(` after the `>` matching a `<` after a name, or -1 when it is no call.
    private static int GenericCallEnd(List<Token> statement, int open, int end)
    {
        var depth = 0;
        for (var index = open; index < end; index++)
        {
            var token = statement[index];
            if (token.IsSymbol("<"))
                depth++;
            else if (token.IsSymbol(">"))
            {
                if (--depth == 0)
                    return index + 1 < end && statement[index + 1].IsSymbol("(") ? index + 1 : -1;
            }
            else if (token.Kind != TokenKind.Identifier && !token.IsSymbol(",") && !token.IsSymbol("?"))
                return -1;
        }

        return -1;
    }

    // Returns the index just past the type, its arguments and any `?`.
    private int TypeAt(List<Token> statement, int at, int end, bool component = false)
    {
        if (at >= end || statement[at].Kind != TokenKind.Identifier)
            return at;
        var name = statement[at];
        var after = at + 1;
        var arguments = new List<string>();
        if (after < end && statement[after].IsSymbol("<"))
        {
            var close = TokenAngles.MatchingClose(statement, after, end);
            arguments = TypeArguments(statement, after, close < 0 ? end : close + 1);
            after = close < 0 ? end : close + 1;
        }

        var nullable = after < end && statement[after].IsSymbol("?");
        if (nullable)
            after++;
        var span = source.Span(name);
        Semantic(span, SemanticKind.Type, false);
        if (!component)
            types.Add(new TypeSpan(span, name.Text, arguments.Count, nullable));
        return after;
    }

    // end is past the `>` that closes the list.
    private List<string> TypeArguments(List<Token> statement, int open, int end)
    {
        var arguments = new List<string>();
        var index = open + 1;
        while (index < end && statement[index].Kind == TokenKind.Identifier)
        {
            var after = TypeAt(statement, index, end);
            arguments.Add(TypeLabel(statement[index..after]));
            index = after;
            if (index < end && statement[index].IsSymbol(","))
                index++;
            else
                break;
        }

        return arguments;
    }
}
