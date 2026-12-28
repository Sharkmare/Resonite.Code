using System.Globalization;
using System.Text;
using Resonite.Code.Scripting;

namespace Resonite.Code.Python.Syntax;

public enum PyTokenKind
{
    Name,
    Number,
    String,
    FormattedString,
    Operator,
    NewLine,
    Indent,
    Dedent,
    End,
}

public sealed record PyToken(PyTokenKind Kind, string Text, string Value, ScriptPosition Position, IReadOnlyList<string> Comments)
{
    public bool Is(string text) => Kind is PyTokenKind.Operator or PyTokenKind.Name && Text == text;
}

public static class PyLexer
{
    // Longest first, so "**=" is not read as "**" and "=".
    private static readonly string[] Operators =
    [
        "**=", "//=", ">>=", "<<=", "->", "==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", ":=", "**", "//", "<<", ">>",
        "+", "-", "*", "/", "%", "<", ">", "=", "(", ")", "[", "]", "{", "}", ",", ":", ".", ";", "@", "&", "|", "^", "~",
    ];

    public static IReadOnlyList<PyToken> Tokenize(string source) => new Scanner(source.Replace("\r\n", "\n", StringComparison.Ordinal).TrimStart('\uFEFF')).Run();

    private sealed class Scanner(string text)
    {
        private readonly List<PyToken> _tokens = [];
        private readonly List<string> _comments = [];
        private readonly Stack<int> _indents = new([0]);
        private int _index;
        private int _line = 1;
        private int _lineStart;
        private int _depth;

        private ScriptPosition Here => new(_line, _index - _lineStart + 1);

        public IReadOnlyList<PyToken> Run()
        {
            while (_index < text.Length)
            {
                if (_depth == 0 && AtLineStart() && !StartLine())
                    continue;
                Next();
            }

            if (_tokens.Count > 0 && _tokens[^1].Kind is not (PyTokenKind.NewLine or PyTokenKind.Dedent or PyTokenKind.Indent))
                Add(PyTokenKind.NewLine, "", "", Here);
            while (_indents.Count > 1)
            {
                _indents.Pop();
                Add(PyTokenKind.Dedent, "", "", Here);
            }

            Add(PyTokenKind.End, "", "", Here);
            return _tokens;
        }

        private bool AtLineStart() => _index == _lineStart;

        // False when the line holds nothing to read: blank or only a comment.
        private bool StartLine()
        {
            var width = 0;
            while (_index < text.Length && text[_index] is ' ' or '\t' or '\f')
            {
                width = text[_index] == '\t' ? (width / 8 + 1) * 8 : width + 1;
                _index++;
            }

            if (_index >= text.Length)
                return false;
            if (text[_index] == '#')
                ReadComment();
            if (_index >= text.Length || text[_index] == '\n')
            {
                NewLine();
                return false;
            }

            if (width > _indents.Peek())
            {
                _indents.Push(width);
                Add(PyTokenKind.Indent, "", "", Here);
            }

            while (width < _indents.Peek())
            {
                _indents.Pop();
                Add(PyTokenKind.Dedent, "", "", Here);
            }

            if (width != _indents.Peek())
                throw new ScriptSyntaxException(Here, "the indentation matches no outer block");
            return true;
        }

        private void NewLine()
        {
            if (_index < text.Length)
                _index++;
            _line++;
            _lineStart = _index;
        }

        private void ReadComment()
        {
            var start = ++_index;
            while (_index < text.Length && text[_index] != '\n')
                _index++;
            if (_depth == 0 && (_tokens.Count == 0 || _tokens[^1].Kind is PyTokenKind.NewLine or PyTokenKind.Indent or PyTokenKind.Dedent))
                _comments.Add(text[start.._index].TrimEnd());
        }

        private void Next()
        {
            var character = text[_index];
            if (character is ' ' or '\t' or '\f')
            {
                _index++;
            }
            else if (character == '#')
            {
                ReadComment();
            }
            else if (character == '\\' && _index + 1 < text.Length && text[_index + 1] == '\n')
            {
                _index++;
                NewLine();
                while (_index < text.Length && text[_index] is ' ' or '\t')
                    _index++;
            }
            else if (character == '\n')
            {
                if (_depth == 0)
                    Add(PyTokenKind.NewLine, "", "", Here);
                NewLine();
            }
            else if (character is '"' or '\'')
            {
                ReadString("", Here);
            }
            else if (char.IsAsciiDigit(character) || character == '.' && _index + 1 < text.Length && char.IsAsciiDigit(text[_index + 1]))
            {
                ReadNumber();
            }
            else if (char.IsLetter(character) || character == '_')
            {
                ReadName();
            }
            else
            {
                ReadOperator();
            }
        }

        private void ReadName()
        {
            var position = Here;
            var start = _index;
            while (_index < text.Length && (char.IsLetterOrDigit(text[_index]) || text[_index] == '_'))
                _index++;
            var word = text[start.._index];
            if (word.Length <= 2 && _index < text.Length && text[_index] is '"' or '\'' && word.All(letter => "rRbBuUfF".Contains(letter, StringComparison.Ordinal)))
                ReadString(word.ToLowerInvariant(), position);
            else
                Add(PyTokenKind.Name, word, word, position);
        }

        private void ReadNumber()
        {
            var position = Here;
            var start = _index;
            while (_index < text.Length && (char.IsLetterOrDigit(text[_index]) || text[_index] is '_' or '.'
                || text[_index] is '+' or '-' && text[_index - 1] is 'e' or 'E' && !text[start.._index].StartsWith("0x", StringComparison.OrdinalIgnoreCase)))
                _index++;
            var word = text[start.._index];
            Add(PyTokenKind.Number, word, word, position);
        }

        private void ReadOperator()
        {
            var position = Here;
            var found = Operators.FirstOrDefault(candidate => string.CompareOrdinal(text, _index, candidate, 0, candidate.Length) == 0)
                ?? throw new ScriptSyntaxException(position, $"unexpected character '{text[_index]}'");
            if (found is "(" or "[" or "{")
                _depth++;
            else if (found is ")" or "]" or "}")
                _depth = Math.Max(0, _depth - 1);
            _index += found.Length;
            Add(PyTokenKind.Operator, found, found, position);
        }

        private void ReadString(string prefix, ScriptPosition position)
        {
            var quote = text[_index];
            var triple = _index + 2 < text.Length && text[_index + 1] == quote && text[_index + 2] == quote;
            var end = new string(quote, triple ? 3 : 1);
            var start = _index;
            _index += end.Length;
            var value = new StringBuilder();
            while (true)
            {
                if (_index >= text.Length || !triple && text[_index] == '\n')
                    throw new ScriptSyntaxException(position, "a string is not closed");
                if (string.CompareOrdinal(text, _index, end, 0, end.Length) == 0)
                    break;
                if (text[_index] == '\\' && !prefix.Contains('r', StringComparison.Ordinal))
                {
                    Escape(value, position);
                }
                else
                {
                    value.Append(text[_index]);
                    if (text[_index] == '\n')
                        NewLine();
                    else
                        _index++;
                }
            }

            _index += end.Length;
            if (prefix.Contains('b', StringComparison.Ordinal))
                throw new ScriptSyntaxException(position, "bytes are not in the subset");
            var written = text[start.._index];
            var formatted = prefix.Contains('f', StringComparison.Ordinal);
            var substitutes = formatted && value.ToString().Replace("{{", "", StringComparison.Ordinal).Contains('{', StringComparison.Ordinal);
            var content = formatted ? value.ToString().Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal) : value.ToString();
            Add(substitutes ? PyTokenKind.FormattedString : PyTokenKind.String, written, content, position);
        }

        private void Escape(StringBuilder value, ScriptPosition position)
        {
            if (_index + 1 >= text.Length)
                throw new ScriptSyntaxException(position, "a string is not closed");
            var code = text[_index + 1];
            _index += 2;
            switch (code)
            {
                case 'n': value.Append('\n'); break;
                case 'r': value.Append('\r'); break;
                case 't': value.Append('\t'); break;
                case 'a': value.Append('\a'); break;
                case 'b': value.Append('\b'); break;
                case 'f': value.Append('\f'); break;
                case 'v': value.Append('\v'); break;
                case >= '0' and <= '7': value.Append(Octal(code)); break;
                case '\\' or '"' or '\'': value.Append(code); break;
                case '\n':
                    _line++;
                    _lineStart = _index;
                    break;
                case 'x': value.Append(Hex(2, position)); break;
                case 'u': value.Append(Hex(4, position)); break;
                case 'U': value.Append(Hex(8, position)); break;
                default: value.Append('\\').Append(code); break;
            }
        }

        private char Octal(char first)
        {
            var code = first - '0';
            for (var digits = 1; digits < 3 && _index < text.Length && text[_index] is >= '0' and <= '7'; digits++)
                code = code * 8 + (text[_index++] - '0');
            return (char)code;
        }

        private string Hex(int digits, ScriptPosition position)
        {
            if (_index + digits > text.Length || !int.TryParse(text.AsSpan(_index, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)
                || code is < 0 or > 0x10FFFF)
                throw new ScriptSyntaxException(position, "a string escape is not a character");
            _index += digits;
            return code > 0xFFFF ? char.ConvertFromUtf32(code) : ((char)code).ToString();
        }

        private void Add(PyTokenKind kind, string written, string value, ScriptPosition position)
        {
            var comments = kind is PyTokenKind.NewLine or PyTokenKind.Indent or PyTokenKind.Dedent || _depth > 1 ? [] : _comments.ToList();
            if (kind is not (PyTokenKind.NewLine or PyTokenKind.Indent or PyTokenKind.Dedent))
                _comments.Clear();
            _tokens.Add(new PyToken(kind, written, value, position, comments));
        }
    }
}
