using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

public enum ContextKind
{
    TopLevel,
    SlotItem,
    ComponentMember,
    MemberValue,
    Type,
    GraphItem,
    Port,
    Output,
}

// Owner is the component or node the place belongs to, written as in the text (a name and its type argument
// count); Member is the member a value is being written for.
public sealed record CursorContext(ContextKind Kind, string? Owner, int OwnerArgumentCount, string? Member);

// Reads what a place in a file is from the tokens before it, so it works on a file that does not parse yet:
// the block it is in (object, slot, component, graph), the call it is an argument of, the statement so far.
public static class CursorContexts
{
    private enum BlockKind
    {
        File,
        Slot,
        Component,
        Graph,
    }

    private sealed record Block(BlockKind Kind, string? Type, int ArgumentCount);

    private sealed record Call(string? Type, int ArgumentCount);

    // line and column count from 1, as the lexer does; the identifier being typed at the place is left out.
    public static CursorContext? At(string text, int line, int column)
    {
        var offset = Offset(text, line, column);
        var start = offset;
        while (start > 0 && Lexer.IsIdentifierPart(text[start - 1]))
            start--;

        List<Token> tokens;
        try
        {
            tokens = Lexer.Tokenize(text[..start]);
        }
        catch (SyntaxException)
        {
            return null;
        }

        tokens.RemoveAll(token => token.Kind == TokenKind.End);
        var blocks = new Stack<Block>([new Block(BlockKind.File, null, 0)]);
        var groups = new Stack<Call?>();
        var statement = new List<Token>();
        Call? lastClosed = null;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == TokenKind.LineEnd || token.IsSymbol(";"))
            {
                statement.Clear();
                continue;
            }

            if (token.IsSymbol("{"))
            {
                blocks.Push(Opened(blocks.Peek(), statement));
                statement.Clear();
                continue;
            }

            if (token.IsSymbol("}"))
            {
                if (blocks.Count > 1)
                    blocks.Pop();
                statement.Clear();
                continue;
            }

            if (token.IsSymbol("("))
                groups.Push(CallBefore(statement));
            else if (token.IsSymbol("["))
                groups.Push(null);
            else if ((token.IsSymbol(")") || token.IsSymbol("]")) && groups.Count > 0)
                lastClosed = groups.Pop();
            statement.Add(token);
        }

        var last = statement.Count > 0 ? statement[^1] : null;
        var block = blocks.Peek();
        if (groups.Count > 0 && groups.Peek() is { Type: not null } call && last is not null && (last.IsSymbol("(") || last.IsSymbol(",")))
            return new CursorContext(ContextKind.Port, call.Type, call.ArgumentCount, null);
        if (last is not null && last.IsSymbol(".") && statement.Count > 1 && statement[^2].IsSymbol(")") && lastClosed?.Type is not null)
            return new CursorContext(ContextKind.Output, lastClosed.Type, lastClosed.ArgumentCount, null);
        if (last is not null && (last.IsSymbol("<") || last.IsSymbol(":")) && IsTypePlace(statement))
            return new CursorContext(ContextKind.Type, null, 0, null);

        return block.Kind switch
        {
            BlockKind.Component when statement.Count == 0 => new CursorContext(ContextKind.ComponentMember, block.Type, block.ArgumentCount, null),
            BlockKind.Component when statement.Count == 2 && statement[0].Kind == TokenKind.Identifier && statement[1].IsSymbol("=") =>
                new CursorContext(ContextKind.MemberValue, block.Type, block.ArgumentCount, statement[0].Text),
            BlockKind.Slot when statement.Count == 0 => new CursorContext(ContextKind.SlotItem, null, 0, null),
            BlockKind.Graph => new CursorContext(ContextKind.GraphItem, null, 0, null),
            BlockKind.File when statement.Count == 0 => new CursorContext(ContextKind.TopLevel, null, 0, null),
            _ => null,
        };
    }

    public static int Offset(string text, int line, int column)
    {
        var offset = 0;
        for (var current = 1; current < line && offset < text.Length; offset++)
            if (text[offset] == '\n')
                current++;
        return Math.Min(text.Length, offset + column - 1);
    }

    private static Block Opened(Block outer, List<Token> statement)
    {
        var first = statement.FirstOrDefault();
        if (first is null)
            return outer.Kind == BlockKind.Graph ? outer : new Block(BlockKind.File, null, 0);
        if (first.IsKeyword("object") || first.IsKeyword("slot"))
            return new Block(BlockKind.Slot, null, 0);
        if (first.IsKeyword("graph") || first.IsKeyword("module") || outer.Kind == BlockKind.Graph)
            return new Block(BlockKind.Graph, null, 0);
        if (outer.Kind == BlockKind.Slot && first.Kind == TokenKind.Identifier)
            return new Block(BlockKind.Component, first.Text, ArgumentCount(statement, 1));
        return new Block(BlockKind.File, null, 0);
    }

    // The call a '(' opens: the type name just before it, with its type arguments counted.
    private static Call? CallBefore(List<Token> statement)
    {
        var end = statement.Count - 1;
        if (end < 0)
            return null;
        if (statement[end].IsSymbol(">"))
        {
            var depth = 0;
            for (var index = end; index >= 0; index--)
            {
                if (statement[index].IsSymbol(">"))
                    depth++;
                else if (statement[index].IsSymbol("<") && --depth == 0)
                    return index > 0 && statement[index - 1].Kind == TokenKind.Identifier
                        ? new Call(statement[index - 1].Text, ArgumentCount(statement, index))
                        : null;
            }

            return null;
        }

        return statement[end].Kind == TokenKind.Identifier ? new Call(statement[end].Text, 0) : null;
    }

    // Counts the top-level arguments of a type argument list starting at a '<'.
    private static int ArgumentCount(List<Token> tokens, int open)
    {
        if (open >= tokens.Count || !tokens[open].IsSymbol("<"))
            return 0;
        var depth = 0;
        var count = 1;
        for (var index = open; index < tokens.Count; index++)
        {
            if (tokens[index].IsSymbol("<"))
                depth++;
            else if (tokens[index].IsSymbol(">") && --depth == 0)
                return count;
            else if (tokens[index].IsSymbol(",") && depth == 1)
                count++;
        }

        return count;
    }

    // A '<' after a type name, or a ':' in a declaration (var, in, out), takes a type.
    private static bool IsTypePlace(List<Token> statement)
    {
        var last = statement[^1];
        if (last.IsSymbol("<"))
            return statement.Count > 1 && statement[^2].Kind == TokenKind.Identifier && char.IsUpper(statement[^2].Text[0]);
        return statement[0].IsKeyword("var") || statement[0].IsKeyword("in") || statement[0].IsKeyword("out") || statement[0].IsSymbol("$");
    }
}
