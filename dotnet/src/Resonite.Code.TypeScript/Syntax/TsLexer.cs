using Resonite.Code.Scripting;

using System.Globalization;
using System.Text;

namespace Resonite.Code.TypeScript.Syntax;

public enum TsTokenKind
{
    Identifier,
    Number,
    String,
    Template,
    Punctuator,
    End,
}

// NewlineBefore ends a statement the way automatic semicolon insertion does.
public sealed record TsToken(TsTokenKind Kind, string Text, string? Value, ScriptPosition Position, bool NewlineBefore, IReadOnlyList<string> Comments,
    bool TemplateHasSubstitution = false)
{
    public bool Is(string punctuator) => Kind == TsTokenKind.Punctuator && Text == punctuator;

    public bool IsWord(string word) => Kind == TsTokenKind.Identifier && Text == word;

    public override string ToString() => Kind switch
    {
        TsTokenKind.End => "the end of the file",
        TsTokenKind.String => $"the string {Text}",
        _ => $"'{Text}'",
    };
}

public static class TsLexer
{
    // Each '>' stays alone so nested type arguments can close.
    private static readonly string[] Punctuators =
    [
        "...", "===", "!==", "**=", "<<=", "&&=", "||=", "??=",
        "=>", "==", "!=", "<=", ">=", "&&", "||", "??", "?.", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "**", "<<",
        "{", "}", "(", ")", "[", "]", ";", ",", "<", ">", "+", "-", "*", "/", "%", "&", "|", "^", "!", "~", "?", ":", "=", ".", "@", "#",
    ];

    public static List<TsToken> Tokenize(string source)
    {
        if (source.Length > 0 && source[0] == '\uFEFF')
            source = source[1..];
        var tokens = new List<TsToken>();
        var comments = new List<string>();
        int index = 0, line = 1, lineStart = 0;
        var newline = true;

        ScriptPosition Here() => new(line, index - lineStart + 1);

        while (true)
        {
            while (index < source.Length)
            {
                char current = source[index];
                if (current == '\n')
                {
                    index++;
                    line++;
                    lineStart = index;
                    newline = true;
                }
                else if (char.IsWhiteSpace(current))
                {
                    index++;
                }
                else if (current == '/' && Peek(source, index + 1) == '/')
                {
                    int end = source.IndexOf('\n', index);
                    if (end < 0)
                        end = source.Length;
                    // Only a comment on its own line belongs to the statement below.
                    if (newline || tokens.Count == 0)
                        comments.Add(source[(index + 2)..end].TrimEnd('\r').TrimEnd());
                    index = end;
                }
                else if (current == '/' && Peek(source, index + 1) == '*')
                {
                    var start = Here();
                    int end = source.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    if (end < 0)
                        throw new ScriptSyntaxException(start, "a /* comment is never closed");
                    for (int scan = index; scan < end; scan++)
                    {
                        if (source[scan] == '\n')
                        {
                            line++;
                            lineStart = scan + 1;
                            newline = true;
                        }
                    }
                    index = end + 2;
                }
                else
                {
                    break;
                }
            }

            var position = Here();
            if (index >= source.Length)
            {
                tokens.Add(new TsToken(TsTokenKind.End, "", null, position, true, comments.ToList()));
                return tokens;
            }

            char first = source[index];
            TsToken token;
            if (char.IsLetter(first) || first is '_' or '$')
            {
                int start = index;
                while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] is '_' or '$'))
                    index++;
                token = new TsToken(TsTokenKind.Identifier, source[start..index], null, position, newline, comments.ToList());
            }
            else if (char.IsDigit(first) || (first == '.' && char.IsDigit(Peek(source, index + 1))))
            {
                int start = index;
                if (first == '0' && Peek(source, index + 1) is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
                {
                    index += 2;
                    while (index < source.Length && (char.IsAsciiHexDigit(source[index]) || source[index] == '_'))
                        index++;
                }
                else
                {
                    while (index < source.Length && (char.IsDigit(source[index]) || source[index] == '_'))
                        index++;
                    if (Peek(source, index) == '.')
                    {
                        index++;
                        while (index < source.Length && (char.IsDigit(source[index]) || source[index] == '_'))
                            index++;
                    }
                    if (Peek(source, index) is 'e' or 'E')
                    {
                        index++;
                        if (Peek(source, index) is '+' or '-')
                            index++;
                        while (index < source.Length && char.IsDigit(source[index]))
                            index++;
                    }
                }
                if (Peek(source, index) == 'n')
                    index++;
                if (index < source.Length && (char.IsLetter(source[index]) || source[index] == '_'))
                    throw new ScriptSyntaxException(Here(), $"'{source[index]}' cannot follow a number");
                token = new TsToken(TsTokenKind.Number, source[start..index], null, position, newline, comments.ToList());
            }
            else if (first is '"' or '\'')
            {
                int start = index;
                var value = ReadString(source, ref index, ref line, ref lineStart, first, position);
                token = new TsToken(TsTokenKind.String, source[start..index], value, position, newline, comments.ToList());
            }
            else if (first == '`')
            {
                int start = index;
                var (value, substitution) = ReadTemplate(source, ref index, ref line, ref lineStart, position);
                token = new TsToken(TsTokenKind.Template, source[start..index], value, position, newline, comments.ToList(), substitution);
            }
            else
            {
                var symbol = Punctuators.FirstOrDefault(candidate => string.CompareOrdinal(source, index, candidate, 0, candidate.Length) == 0)
                    ?? throw new ScriptSyntaxException(position, $"unexpected character '{first}'");
                index += symbol.Length;
                token = new TsToken(TsTokenKind.Punctuator, symbol, null, position, newline, comments.ToList());
            }

            tokens.Add(token);
            comments.Clear();
            newline = false;
        }
    }

    private static char Peek(string source, int index) => index < source.Length ? source[index] : '\0';

    private static string ReadString(string source, ref int index, ref int line, ref int lineStart, char quote, ScriptPosition position)
    {
        var text = new StringBuilder();
        index++;
        while (true)
        {
            if (index >= source.Length || source[index] == '\n')
                throw new ScriptSyntaxException(position, "a string is never closed");
            char current = source[index++];
            if (current == quote)
                return text.ToString();
            if (current != '\\')
            {
                text.Append(current);
                continue;
            }
            ReadEscape(source, ref index, ref line, ref lineStart, text, position);
        }
    }

    private static (string Value, bool Substitution) ReadTemplate(string source, ref int index, ref int line, ref int lineStart, ScriptPosition position)
    {
        var text = new StringBuilder();
        var substitution = false;
        index++;
        while (true)
        {
            if (index >= source.Length)
                throw new ScriptSyntaxException(position, "a template literal is never closed");
            char current = source[index++];
            if (current == '`')
                return (text.ToString(), substitution);
            if (current == '\n')
            {
                line++;
                lineStart = index;
            }
            if (current == '$' && Peek(source, index) == '{')
                substitution = true;
            if (current == '\\')
                ReadEscape(source, ref index, ref line, ref lineStart, text, position);
            else
                text.Append(current);
        }
    }

    private static void ReadEscape(string source, ref int index, ref int line, ref int lineStart, StringBuilder text, ScriptPosition position)
    {
        if (index >= source.Length)
            throw new ScriptSyntaxException(position, "a string ends in a lone backslash");
        char escape = source[index++];
        switch (escape)
        {
            case 'n': text.Append('\n'); break;
            case 'r': text.Append('\r'); break;
            case 't': text.Append('\t'); break;
            case 'b': text.Append('\b'); break;
            case 'f': text.Append('\f'); break;
            case 'v': text.Append('\v'); break;
            case '0' when !char.IsDigit(Peek(source, index)): text.Append('\0'); break;
            case 'x':
                text.Append((char)HexValue(source, ref index, 2, position));
                break;
            case 'u' when Peek(source, index) == '{':
            {
                int close = source.IndexOf('}', index);
                if (close < 0 || !int.TryParse(source.AsSpan(index + 1, close - index - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int codePoint) || codePoint is < 0 or > 0x10FFFF or >= 0xD800 and <= 0xDFFF)
                    throw new ScriptSyntaxException(position, "a \\u{...} escape is not a code point");
                text.Append(char.ConvertFromUtf32(codePoint));
                index = close + 1;
                break;
            }
            case 'u':
                text.Append((char)HexValue(source, ref index, 4, position));
                break;
            case '\r' when Peek(source, index) != '\n':
                break;
            case '\r':
                index++;
                goto case '\n';
            case '\n':
                line++;
                lineStart = index;
                break;
            default:
                text.Append(escape);
                break;
        }
    }

    private static int HexValue(string source, ref int index, int digits, ScriptPosition position)
    {
        if (index + digits > source.Length || !int.TryParse(source.AsSpan(index, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value))
            throw new ScriptSyntaxException(position, "an escape needs hexadecimal digits");
        index += digits;
        return value;
    }
}
