using Resonite.Code.Syntax;
using Resonite.Code.Ui;

namespace Resonite.Code.LanguageServer;

/// <summary>What the UIX vocabulary offers at a place inside a ui block, read from the tokens before it.</summary>
public static class UiCompletions
{
    private static readonly string[] PressVerbs = ["toggle", "set", "cycle", "edit", "impulse"];
    private static readonly string[] TargetVerbs = ["toggle", "set", "cycle", "edit"];

    private enum BlockKind
    {
        Other,
        Ui,
        Styles,
        Sheet,
        Element,
        InlineStyle,
    }

    private sealed record Block(BlockKind Kind, string? ElementType);

    // Null when the place is outside a ui block, or inside a value block of one.
    public static IReadOnlyList<Completion>? At(string text, int line, int column, UiVocabulary vocabulary)
    {
        int offset = CursorContexts.Offset(text, line, column);
        int start = offset;
        while (start > 0 && Lexer.IsIdentifierPart(text[start - 1]))
            start--;
        bool afterAt = start > 0 && text[start - 1] == '@';
        if (afterAt)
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
        var blocks = new Stack<Block>([new Block(BlockKind.Other, null)]);
        var statement = new List<Token>();
        var declaredIds = new List<string>();
        var sheetNames = new List<string>();
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.LineEnd || token.IsSymbol(";"))
            {
                statement.Clear();
            }
            else if (token.IsSymbol("{"))
            {
                var opened = Opened(blocks.Peek(), statement, sheetNames);
                blocks.Push(opened);
                statement.Clear();
            }
            else if (token.IsSymbol("}"))
            {
                if (blocks.Count > 1)
                    blocks.Pop();
                statement.Clear();
            }
            else
            {
                if (statement.Count > 0 && statement[^1].IsKeyword("as") && token.Kind is TokenKind.Identifier or TokenKind.String)
                    declaredIds.Add(token.Text);
                statement.Add(token);
            }
        }

        var block = blocks.Peek();
        if (block.Kind is BlockKind.Other or BlockKind.Styles)
            return null;
        var wholeDocumentIds = IdsOf(text);
        string? last = statement.Count > 0 ? statement[^1].Text : null;
        if (block.Kind == BlockKind.Element && statement.Count == 1 && last == "press")
            return Verbs(block, vocabulary);
        if (block.Kind == BlockKind.Element && statement.Count == 1 && last == "bind")
            return Targets(declaredIds, afterAt);
        if (block.Kind == BlockKind.Element && statement.Count == 2 && statement[0].Text == "press" && TargetVerbs.Contains(statement[1].Text))
            return Targets(wholeDocumentIds, afterAt);
        if (statement.Count == 2 && statement[1].IsSymbol("=") && block.ElementType is { } type && statement[0].Text == "valueType"
            && vocabulary.ValueTypes.TryGetValue(type, out var valueTypes))
            return valueTypes.Select(name => new Completion($"\"{name}\"", CompletionItemKind.EnumMember, "value type")).ToList();
        if (statement.Count == 0)
            return Start(block, vocabulary);
        if (last == "style" && block.Kind == BlockKind.Element)
            return sheetNames.Select(name => new Completion(name, CompletionItemKind.Class, "style sheet")).ToList();
        return null;
    }

    private static Block Opened(Block parent, List<Token> statement, List<string> sheetNames)
    {
        string? first = statement.Count > 0 ? statement[0].Text : null;
        if (parent.Kind == BlockKind.Other)
            return first == "ui" && statement.Count >= 2 ? new Block(BlockKind.Ui, null) : new Block(BlockKind.Other, null);
        if (parent.Kind == BlockKind.Ui)
            return first == "styles" && statement.Count == 1 ? new Block(BlockKind.Styles, null) : Element(statement);
        if (parent.Kind == BlockKind.Styles)
        {
            if (first is not null)
                sheetNames.Add(first);
            return new Block(BlockKind.Sheet, null);
        }

        if (parent.Kind != BlockKind.Element || statement.Count == 0 || statement[^1].Text == "=" || first is "bind" or "press")
            return new Block(BlockKind.Other, null);
        if (statement[^1].Text == "style" && statement.Count >= 2)
            return new Block(BlockKind.InlineStyle, null);
        return Element(statement);
    }

    private static Block Element(List<Token> statement) =>
        statement.Count > 0 && statement[0].Kind == TokenKind.Identifier && !(statement.Count > 1 && statement[1].IsSymbol("="))
            ? statement[^1].Text == "style" && statement.Count >= 2 ? new Block(BlockKind.InlineStyle, null) : new Block(BlockKind.Element, statement[0].Text)
            : new Block(BlockKind.Other, null);

    private static List<Completion> Start(Block block, UiVocabulary vocabulary)
    {
        var items = new List<Completion>();
        if (block.Kind == BlockKind.Ui)
            items.Add(new Completion("styles", CompletionItemKind.Keyword, "style sheets"));
        if (block.Kind is BlockKind.Sheet or BlockKind.InlineStyle)
        {
            items.Add(new Completion("use", CompletionItemKind.Property, "inherit another sheet"));
            items.AddRange(vocabulary.StyleKeys.Select(key => new Completion(key, CompletionItemKind.Property, "style key")));
            return items;
        }

        UiTypeNames? names = null;
        if (block.ElementType is not null)
            vocabulary.Types.TryGetValue(block.ElementType, out names);
        if (names is not null)
        {
            items.AddRange(names.Props.Select(prop => new Completion(prop, CompletionItemKind.Property, $"{block.ElementType} prop")));
            if (names.Bind)
                items.Add(new Completion("bind", CompletionItemKind.Keyword, "bind to a member or dynamic variable"));
            if (names.Action)
                items.Add(new Completion("press", CompletionItemKind.Keyword, "press action"));
        }

        bool holdsElements = block.Kind == BlockKind.Ui || names is { Container: true } || block.ElementType is "canvas" or "repeat";
        if (holdsElements)
            items.AddRange(vocabulary.Types.Keys.Select(type => new Completion(type, CompletionItemKind.Class, "element type")));
        return items;
    }

    private static List<Completion> Verbs(Block block, UiVocabulary vocabulary) =>
        block.ElementType is { } type && vocabulary.Types.TryGetValue(type, out var names) && names.Action
            ? PressVerbs.Select(verb => new Completion(verb, CompletionItemKind.Keyword, "press action")).ToList()
            : [];

    private static List<Completion> Targets(IEnumerable<string> ids, bool afterAt) =>
        ids.Distinct().Select(id => new Completion(afterAt ? id : "@" + id, CompletionItemKind.Field, "element id")).ToList();

    private static List<string> IdsOf(string text)
    {
        var ids = new List<string>();
        try
        {
            var tokens = Lexer.Tokenize(text);
            for (int index = 1; index < tokens.Count; index++)
                if (tokens[index - 1].IsKeyword("as") && tokens[index].Kind is TokenKind.Identifier or TokenKind.String)
                    ids.Add(tokens[index].Text);
        }
        catch (SyntaxException)
        {
        }

        return ids;
    }
}
