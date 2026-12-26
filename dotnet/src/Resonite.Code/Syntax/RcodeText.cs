using System.Globalization;
using System.Numerics;
using System.Text;

namespace Resonite.Code.Syntax;

public static class RcodeText
{
    public static bool IsIdentifier(string text) => Lexer.IsWord(text) && !Lexer.Keywords.Contains(text);

    public static string Name(string name) => IsIdentifier(name) ? name : String(name);

    public static string String(string text, Func<char, bool>? escapeAlso = null)
    {
        var builder = new StringBuilder("\"");
        foreach (char character in text)
            builder.Append(character switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when character < ' ' || escapeAlso?.Invoke(character) == true => $"\\u{(int)character:x4}",
                _ => character.ToString(),
            });
        return builder.Append('"').ToString();
    }

    public static string? Float(float value)
    {
        if (!float.IsFinite(value))
            return null;
        if (value == 0 && float.IsNegative(value))
            return "-0.0";
        string shortest = value.ToString("R", CultureInfo.InvariantCulture);
        // A float reads back as a narrowed double, so the shortest text is kept only if it narrows exactly.
        return (float)double.Parse(shortest, CultureInfo.InvariantCulture) == value ? Real(shortest, value) : Double(value);
    }

    public static string? Double(double value)
    {
        if (!double.IsFinite(value))
            return null;
        // An integer literal reads as a decimal, which has no negative zero.
        return value == 0 && double.IsNegative(value) ? "-0.0" : Real(value.ToString("R", CultureInfo.InvariantCulture), value);
    }

    private static string Real(string shortest, double value) =>
        BigInteger.TryParse(shortest, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) && whole != new BigInteger(value)
            ? shortest + ".0"
            : shortest;
}
