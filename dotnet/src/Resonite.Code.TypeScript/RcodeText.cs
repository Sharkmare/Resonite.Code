using System.Globalization;
using System.Text;
using Resonite.Code.Syntax;
using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

/// <summary>Writes Resonite Code one line at a time, and remembers for every line the TypeScript position it came from,
/// so a finding of the checker can be given back at the place the author wrote.</summary>
internal sealed class RcodeWriter
{
    private readonly StringBuilder _text = new();
    private readonly List<TsPosition> _lineSources = [];
    private int _depth;

    public IReadOnlyList<TsPosition> LineSources => _lineSources;

    public string Text => _text.ToString();

    public void Line(string line, TsPosition source)
    {
        _text.Append(' ', _depth * 2).Append(line).Append('\n');
        _lineSources.Add(source);
    }

    public void Comments(IReadOnlyList<string> comments, TsPosition source)
    {
        foreach (var comment in comments)
            Line(comment.Length == 0 ? "//" : "// " + comment.TrimStart(), source);
    }

    public void BlankLine(TsPosition source)
    {
        if (_text.Length > 0 && !_text.ToString().EndsWith("{\n", StringComparison.Ordinal) && !_text.ToString().EndsWith("\n\n", StringComparison.Ordinal))
        {
            _text.Append('\n');
            _lineSources.Add(source);
        }
    }

    public void Open(string line, TsPosition source)
    {
        Line(line + " {", source);
        _depth++;
    }

    /// <summary>Ends a block and opens the next on the same line: `} else {`.</summary>
    public void Reopen(string line, TsPosition source)
    {
        _depth--;
        Open(line, source);
    }

    public void Close(TsPosition source)
    {
        _depth--;
        Line("}", source);
    }
}

/// <summary>How Resonite Code writes names, paths, strings and numbers.</summary>
internal static class RcodeLexical
{
    public static bool IsIdentifier(string text) =>
        text.Length > 0 && (char.IsLetter(text[0]) || text[0] == '_') && text.All(character => char.IsLetterOrDigit(character) || character == '_');

    public static bool IsKeyword(string text) => Lexer.Keywords.Contains(text) || text == "typeof";

    /// <summary>A slot, object or graph name: an identifier when it is one, else a string.</summary>
    public static string Name(string name) => IsIdentifier(name) && !IsKeyword(name) ? name : String(name);

    /// <summary>A variable path after `$`, `var` or `space`: bare when every character is a path character.</summary>
    public static string Path(string path) => path.Length > 0 && path.All(Lexer.IsPathCharacter) && !IsKeyword(path) ? path : String(path);

    public static string String(string value)
    {
        var text = new StringBuilder("\"");
        foreach (char character in value)
        {
            switch (character)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    if (char.IsControl(character) || char.IsSurrogate(character) || character is '\u2028' or '\u2029' || character > '\u007E' && !char.IsLetterOrDigit(character))
                        text.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        text.Append(character);
                    break;
            }
        }
        return text.Append('"').ToString();
    }

    /// <summary>A TypeScript number in the form Resonite Code reads, or null when it has none (a bigint). Hex, binary and
    /// octal integers become decimal; separators go; `.5` gains its zero.</summary>
    public static string? Number(string text)
    {
        if (text.EndsWith('n'))
            return null;
        text = text.Replace("_", "", StringComparison.Ordinal);
        if (text.Length > 2 && text[0] == '0' && char.IsLetter(text[1]))
        {
            int radix = char.ToLowerInvariant(text[1]) switch { 'x' => 16, 'b' => 2, _ => 8 };
            var value = System.Numerics.BigInteger.Zero;
            foreach (char digit in text[2..])
                value = value * radix + Convert.ToInt32(digit.ToString(), 16);
            return value.ToString(CultureInfo.InvariantCulture);
        }
        if (text.StartsWith('.'))
            text = "0" + text;
        if (text.EndsWith('.'))
            text += "0";
        return text.Replace(".e", ".0e", StringComparison.OrdinalIgnoreCase);
    }
}
