using System.Globalization;
using System.Text;

namespace Resonite.Code.Syntax;

public readonly record struct SourcePosition(int Line, int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}

public sealed class SyntaxException(SourcePosition position, string message) : Exception(message)
{
    public SourcePosition Position { get; } = position;
}

public enum TokenKind
{
    Identifier,
    Keyword,
    String,
    Integer,
    Number,
    Path,
    Symbol,
    LineEnd,
    End,
}

public sealed record Token(TokenKind Kind, string Text, object? Value, SourcePosition Position)
{
    public bool Is(TokenKind kind, string text) => Kind == kind && Text == text;

    public bool IsSymbol(string text) => Is(TokenKind.Symbol, text);

    public bool IsKeyword(string text) => Is(TokenKind.Keyword, text);

    public override string ToString() => Kind switch
    {
        TokenKind.LineEnd => "a line end",
        TokenKind.End => "the end of the file",
        TokenKind.String => $"the string \"{Text}\"",
        _ => $"'{Text}'",
    };
}

public static class Lexer
{
    public static readonly IReadOnlySet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "object", "slot", "graph", "module", "external", "space", "var", "in", "out", "let", "when", "if", "else",
        "runs", "drive", "fire", "emit", "via", "as", "where", "index", "true", "false", "null", "impulse",
    };

    // Longest first, so "||" is not read as two "|".
    private static readonly string[] Symbols =
    [
        ":=", "==", "!=", "<=", ">=", "&&", "||",
        "{", "}", "(", ")", "[", "]", "<", ">", ",", ".", ":", "=", "@", "$", "!", "-", "+", "*", "/", "%", "?", "|", ";",
    ];

    public static List<Token> Tokenize(string source)
    {
        if (source.Length > 0 && source[0] == '\uFEFF')
            throw new SyntaxException(new SourcePosition(1, 1), "the file starts with a byte order mark");
        var tokens = new List<Token>();
        var scanner = new Scanner(source);
        // Inside ( or [ a line end or `;` ends nothing, until a { inside makes it an end again.
        var open = new Stack<char>();
        var pathNext = false;
        while (true)
        {
            scanner.SkipSpacesAndComments();
            var position = scanner.Position;
            if (scanner.AtEnd)
            {
                tokens.Add(new Token(TokenKind.End, "", null, position));
                return tokens;
            }

            var current = scanner.Peek();
            if (current is '\n' or '\r')
            {
                scanner.ReadLineBreak();
                if (open.Count == 0 || open.Peek() == '{')
                    tokens.Add(new Token(TokenKind.LineEnd, "\n", null, position));
                continue;
            }

            if (pathNext && current != '(')
            {
                pathNext = false;
                tokens.Add(current == '"' ? ReadString(scanner, position) : ReadPath(scanner, position));
                continue;
            }

            if (current == '"')
            {
                tokens.Add(ReadString(scanner, position));
                continue;
            }

            if (char.IsAsciiDigit(current))
            {
                tokens.Add(ReadNumber(scanner, position));
                continue;
            }

            if (IsIdentifierStart(current))
            {
                var word = scanner.ReadWhile(IsIdentifierPart);
                var isKeyword = Keywords.Contains(word);
                tokens.Add(new Token(isKeyword ? TokenKind.Keyword : TokenKind.Identifier, word, null, position));
                scanner.SkipSpacesAndComments();
                pathNext = isKeyword && word is "var" or "space" && scanner.Peek() != '=';
                continue;
            }

            var symbol = Symbols.FirstOrDefault(scanner.StartsWith)
                ?? throw new SyntaxException(position, $"unexpected character '{current}'");
            scanner.Advance(symbol.Length);
            if (symbol is ";")
            {
                if (open.Count == 0 || open.Peek() == '{')
                    tokens.Add(new Token(TokenKind.LineEnd, ";", null, position));
                continue;
            }

            if (symbol is "(" or "[" or "{")
                open.Push(symbol[0]);
            else if (symbol is ")" or "]" or "}" && open.Count > 0)
                open.Pop();
            tokens.Add(new Token(TokenKind.Symbol, symbol, null, position));
            if (symbol == "$")
                pathNext = true;
            else if (symbol == "(" && tokens.Count >= 2 && tokens[^2].IsSymbol("$"))
                pathNext = true;
        }
    }

    public static bool IsIdentifierStart(char character) => char.IsLetter(character) || character == '_';

    public static bool IsIdentifierPart(char character) => char.IsLetterOrDigit(character) || character == '_';

    public static bool IsWord(string text) => text.Length > 0 && IsIdentifierStart(text[0]) && text.All(IsIdentifierPart);

    public static bool IsPathCharacter(char character) => char.IsLetterOrDigit(character) || character is '/' or '.' or '-' or '_';

    private static Token ReadPath(Scanner scanner, SourcePosition position)
    {
        var path = scanner.ReadWhile(IsPathCharacter);
        if (path.Length == 0)
            throw new SyntaxException(position, "a variable path was expected");
        return new Token(TokenKind.Path, path, path, position);
    }

    private static Token ReadString(Scanner scanner, SourcePosition position)
    {
        scanner.Advance(1);
        var text = new StringBuilder();
        while (true)
        {
            if (scanner.AtEnd || scanner.Peek() is '\n' or '\r')
                throw new SyntaxException(position, "the string is not closed on its line");
            var character = scanner.Read();
            if (character == '"')
                return new Token(TokenKind.String, text.ToString(), text.ToString(), position);
            if (character != '\\')
            {
                text.Append(character);
                continue;
            }

            var escape = scanner.AtEnd ? '\0' : scanner.Read();
            switch (escape)
            {
                case '"': text.Append('"'); break;
                case '\\': text.Append('\\'); break;
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 't': text.Append('\t'); break;
                case 'u':
                    var hex = scanner.ReadCount(4);
                    if (hex.Length != 4 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        throw new SyntaxException(position, "\\u takes four hexadecimal digits");
                    text.Append((char)code);
                    break;
                default:
                    throw new SyntaxException(position, $"unknown escape \\{escape}");
            }
        }
    }

    private static Token ReadNumber(Scanner scanner, SourcePosition position)
    {
        var text = new StringBuilder(scanner.ReadWhile(char.IsAsciiDigit));
        var isInteger = true;
        if (scanner.Peek() == '.' && char.IsAsciiDigit(scanner.Peek(1)))
        {
            isInteger = false;
            text.Append(scanner.Read());
            text.Append(scanner.ReadWhile(char.IsAsciiDigit));
        }

        if (scanner.Peek() is 'e' or 'E')
        {
            var signLength = scanner.Peek(1) is '+' or '-' ? 1 : 0;
            if (char.IsAsciiDigit(scanner.Peek(1 + signLength)))
            {
                isInteger = false;
                text.Append(scanner.ReadCount(1 + signLength));
                text.Append(scanner.ReadWhile(char.IsAsciiDigit));
            }
        }

        if (IsIdentifierStart(scanner.Peek()))
            throw new SyntaxException(position, $"a number runs into '{scanner.Peek()}'");
        var literal = text.ToString();
        if (NumberProblem(literal) is { } problem)
            throw new SyntaxException(position, problem);
        return isInteger
            ? new Token(TokenKind.Integer, literal, decimal.Parse(literal, NumberStyles.None, CultureInfo.InvariantCulture), position)
            : new Token(TokenKind.Number, literal, double.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture), position);
    }

    public static string? NumberProblem(string literal)
    {
        if (literal.All(char.IsAsciiDigit))
            return decimal.TryParse(literal, NumberStyles.None, CultureInfo.InvariantCulture, out var whole) && whole <= ulong.MaxValue
                ? null
                : $"the integer {literal} is larger than any integer type";
        if (!double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return $"{literal} is not a number";
        if (!double.IsFinite(number))
            return $"{literal} is past the range of a double";
        return number == 0 && literal.TakeWhile(character => character is not ('e' or 'E')).Any(character => character is > '0' and <= '9')
            ? $"{literal} is too small for a double"
            : null;
    }

    private sealed class Scanner(string source)
    {
        private int _offset;
        private int _line = 1;
        private int _column = 1;

        public bool AtEnd => _offset >= source.Length;

        public SourcePosition Position => new(_line, _column);

        public char Peek(int ahead = 0) => _offset + ahead < source.Length ? source[_offset + ahead] : '\0';

        public bool StartsWith(string text) => string.CompareOrdinal(source, _offset, text, 0, text.Length) == 0;

        public char Read()
        {
            var character = source[_offset];
            Advance(1);
            return character;
        }

        public void Advance(int count)
        {
            for (var step = 0; step < count && _offset < source.Length; step++)
            {
                _offset++;
                _column++;
            }
        }

        public string ReadCount(int count)
        {
            var available = Math.Min(count, source.Length - _offset);
            var text = source.Substring(_offset, available);
            Advance(available);
            return text;
        }

        public string ReadWhile(Func<char, bool> accept)
        {
            var start = _offset;
            while (!AtEnd && accept(source[_offset]))
                Advance(1);
            return source[start.._offset];
        }

        public void ReadLineBreak()
        {
            if (Peek() == '\r' && Peek(1) == '\n')
                _offset++;
            _offset++;
            _line++;
            _column = 1;
        }

        public void SkipSpacesAndComments()
        {
            while (!AtEnd)
            {
                if (Peek() is ' ' or '\t')
                    Advance(1);
                else if (Peek() == '/' && Peek(1) == '/')
                    ReadWhile(character => character is not ('\n' or '\r'));
                else
                    return;
            }
        }
    }
}
