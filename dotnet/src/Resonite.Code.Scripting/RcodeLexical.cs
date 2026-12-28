using System.Globalization;
using Resonite.Code.Syntax;

namespace Resonite.Code.Scripting;

internal static class RcodeLexical
{
    public static bool IsKeyword(string text) => Lexer.Keywords.Contains(text) || text == "typeof";

    public static string Name(string name) => Lexer.IsWord(name) && !IsKeyword(name) ? name : String(name);

    public static string Path(string path) => path.Length > 0 && path.All(Lexer.IsPathCharacter) && !IsKeyword(path) ? path : String(path);

    public static string String(string value) => RcodeText.String(value, character =>
        char.IsControl(character) || char.IsSurrogate(character) || character is '\u2028' or '\u2029' || character > '\u007E' && !char.IsLetterOrDigit(character));

    public static string? NumberProblem(string text) =>
        Number(text) is { } written ? Lexer.NumberProblem(written) : $"{text} is not a number";

    public static string? Number(string text)
    {
        if (text.EndsWith('n'))
            return null;
        text = text.Replace("_", "", StringComparison.Ordinal);
        if (text.Length > 1 && text[0] == '0' && char.ToLowerInvariant(text[1]) is 'x' or 'b' or 'o')
        {
            int radix = char.ToLowerInvariant(text[1]) switch { 'x' => 16, 'b' => 2, _ => 8 };
            var value = System.Numerics.BigInteger.Zero;
            foreach (char digit in text[2..])
            {
                int place = char.IsAsciiHexDigit(digit) ? Convert.ToInt32(digit.ToString(), 16) : radix;
                if (place >= radix)
                    return null;
                value = value * radix + place;
            }
            return text.Length > 2 ? value.ToString(CultureInfo.InvariantCulture) : null;
        }
        if (text.StartsWith('.'))
            text = "0" + text;
        if (text.EndsWith('.'))
            text += "0";
        return text.Replace(".e", ".0e", StringComparison.OrdinalIgnoreCase);
    }
}
