using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

/// <summary>A span on one line; line and column count from 1, as the lexer's do.</summary>
public readonly record struct SourceSpan(int Line, int Column, int Length)
{
    public int EndColumn => Column + Length;

    public bool Contains(int line, int column) => line == Line && column >= Column && column <= EndColumn;
}

/// <summary>A document's text with what the features need from it beyond the parser.</summary>
public sealed class SourceText
{
    private readonly int[] lineStarts;

    public SourceText(string text)
    {
        Text = text;
        var starts = new List<int> { 0 };
        for (var offset = 0; offset < text.Length; offset++)
            if (text[offset] == '\n')
                starts.Add(offset + 1);
        lineStarts = [.. starts];
        Tokens = TolerantTokens(text);
    }

    public string Text { get; }

    public int LineCount => lineStarts.Length;

    /// <summary>Every token but End; a line the lexer refuses is dropped and lexing goes on after it, so one bad line costs only that line.</summary>
    public IReadOnlyList<Token> Tokens { get; }

    public string Line(int line)
    {
        if (line < 1 || line > lineStarts.Length)
            return "";
        var start = lineStarts[line - 1];
        var end = line < lineStarts.Length ? lineStarts[line] : Text.Length;
        return Text[start..end].TrimEnd('\n', '\r');
    }

    public int Offset(int line, int column) =>
        line < 1 ? 0 : line > lineStarts.Length ? Text.Length : Math.Min(Text.Length, lineStarts[line - 1] + column - 1);

    /// <summary>A string's span covers its quotes and escapes as written.</summary>
    public SourceSpan Span(Token token)
    {
        if (token.Kind != TokenKind.String)
            return new SourceSpan(token.Position.Line, token.Position.Column, Math.Max(1, token.Text.Length));
        var start = Offset(token.Position.Line, token.Position.Column);
        var at = start + 1;
        while (at < Text.Length && Text[at] is not ('"' or '\n' or '\r'))
            at += Text[at] == '\\' ? 2 : 1;
        return new SourceSpan(token.Position.Line, token.Position.Column, Math.Min(Text.Length, at + 1) - start);
    }

    /// <summary>The line comments; a // inside a string is not one.</summary>
    public IEnumerable<SourceSpan> Comments()
    {
        for (var line = 1; line <= LineCount; line++)
        {
            var text = Line(line);
            var inString = false;
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (inString)
                {
                    if (character == '\\')
                        index++;
                    else if (character == '"')
                        inString = false;
                    continue;
                }

                if (character == '"')
                    inString = true;
                else if (character == '/' && index + 1 < text.Length && text[index + 1] == '/')
                {
                    yield return new SourceSpan(line, index + 1, text.Length - index);
                    break;
                }
            }
        }
    }

    private List<Token> TolerantTokens(string text)
    {
        var tokens = new List<Token>();
        var firstLine = 1;
        while (firstLine <= lineStarts.Length)
        {
            var rest = text[lineStarts[firstLine - 1]..];
            try
            {
                Append(tokens, Lexer.Tokenize(rest), firstLine - 1);
                return tokens;
            }
            catch (SyntaxException refused)
            {
                var badLine = firstLine - 1 + refused.Position.Line;
                if (badLine > firstLine)
                    Append(tokens, Lexer.Tokenize(text[lineStarts[firstLine - 1]..lineStarts[badLine - 1]]), firstLine - 1);
                tokens.Add(new Token(TokenKind.LineEnd, "\n", null, new SourcePosition(badLine, 1)));
                firstLine = badLine + 1;
            }
        }

        return tokens;
    }

    private static void Append(List<Token> tokens, List<Token> lexed, int lineShift)
    {
        foreach (var token in lexed)
        {
            if (token.Kind == TokenKind.End)
                continue;
            tokens.Add(lineShift == 0 ? token : token with { Position = new SourcePosition(token.Position.Line + lineShift, token.Position.Column) });
        }
    }
}
