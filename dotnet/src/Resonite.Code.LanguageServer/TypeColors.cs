using System.Globalization;
using System.Text.RegularExpressions;

namespace Resonite.Code.LanguageServer;

/// <summary>A colour as the engine's colorX holds it: sRGB channels and alpha, 0 to 1.</summary>
public readonly record struct Rgba(float R, float G, float B, float A)
{
    public string Hex => string.Create(CultureInfo.InvariantCulture, $"#{Channel(R):x2}{Channel(G):x2}{Channel(B):x2}");

    private static int Channel(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f, MidpointRounding.AwayFromZero);
}

/// <summary>The colours Resonite gives ProtoFlux data types, ported from DatatypeColorHelper.GetTypeColor and the ProtoFlux.Core TypeHelper it calls.</summary>
public static partial class TypeColors
{
    private static readonly Rgba ColorBase = new(1f, 1f, 0f, 1f);
    private static readonly Rgba ColorXBase = new(1f, 0.5f, 0f, 1f);
    private static readonly Rgba SignedBase = new(0f, 1f, 0f, 1f);
    private static readonly Rgba UnsignedBase = new(0f, 1f, 0.5f, 1f);
    private static readonly Rgba FloatBase = new(0f, 1f, 1f, 1f);
    private static readonly Rgba QuaternionBase = new(0f, 0.5f, 1f, 1f);
    private static readonly Rgba DecimalBase = new(0f, 0f, 1f, 1f);

    // ClassifyPrimitive with GetPrimitiveClassRank, and the class's GetPrimitiveClassMaxRank.
    private static readonly Dictionary<string, (Rgba Base, int Rank, int MaxRank)> Primitives = new(StringComparer.Ordinal)
    {
        ["sbyte"] = (SignedBase, 0, 3), ["short"] = (SignedBase, 1, 3), ["int"] = (SignedBase, 2, 3), ["long"] = (SignedBase, 3, 3),
        ["byte"] = (UnsignedBase, 0, 3), ["ushort"] = (UnsignedBase, 1, 3), ["uint"] = (UnsignedBase, 2, 3), ["ulong"] = (UnsignedBase, 3, 3),
        ["float"] = (FloatBase, 0, 1), ["double"] = (FloatBase, 1, 1),
    };

    private const string ElementTypes = "bool|sbyte|short|int|long|byte|ushort|uint|ulong|float|double";

    [GeneratedRegex($"^({ElementTypes})([234])$")]
    private static partial Regex Vector();

    [GeneratedRegex("^(float|double)Q$")]
    private static partial Regex Quaternion();

    [GeneratedRegex("^(float|double)([234])x\\2$")]
    private static partial Regex Matrix();

    /// <summary>GetTypeColor; clrName is the engine's Type.Name, which a type with no fixed colour takes its CRC-32 hue from.</summary>
    public static Rgba Of(string name, string? clrName = null)
    {
        switch (name)
        {
            case "bool": return new Rgba(0.3f, 0.3f, 0.3f, 1f);
            case "char": return new Rgba(0.6392157f, 37f / 85f, 7f / 85f, 1f);
            case "string": return new Rgba(0.6392157f, 7f / 85f, 7f / 85f, 1f);
            case "color": return ColorBase;
            case "colorX": return ColorXBase;
            case "decimal": return DecimalBase;
            case "Slot": return new Rgba(0.75f, 1f, 0.5f, 1f);
            case "User": return new Rgba(1f, 0.5f, 1f, 1f);
        }

        if (Primitives.TryGetValue(name, out var primitive))
            return LerpPrimitive(primitive.Base, primitive.Rank / (float)primitive.MaxRank);
        if (Vector().Match(name) is { Success: true } vector)
            return Of(vector.Groups[1].Value);
        if (Quaternion().Match(name) is { Success: true } quaternion)
            return LerpPrimitive(QuaternionBase, quaternion.Groups[1].Value == "double" ? 1f : 0f);
        if (Matrix().Match(name) is { Success: true } matrix)
            return Of(matrix.Groups[1].Value);
        return Hue(clrName ?? name);
    }

    /// <summary>A nullable value type takes the colour of its type at half alpha.</summary>
    public static Rgba Nullable(Rgba inner) => inner with { A = inner.A * 0.5f };

    /// <summary>A value type the engine colours by kind (primitive, vector, quaternion, matrix, colour) rather than by a hue.</summary>
    public static bool IsPlainValueType(string name) =>
        name is "bool" or "char" or "string" or "color" or "colorX" or "decimal"
        || Primitives.ContainsKey(name) || Vector().IsMatch(name) || Quaternion().IsMatch(name) || Matrix().IsMatch(name);

    /// <summary>The element type of a value constructor (float3 and colorX take floats), null for any other call.</summary>
    public static string? ConstructorElement(string name)
    {
        if (name is "color" or "colorX")
            return "float";
        if (Vector().Match(name) is { Success: true } vector)
            return vector.Groups[1].Value;
        if (Quaternion().Match(name) is { Success: true } quaternion)
            return quaternion.Groups[1].Value;
        if (Matrix().Match(name) is { Success: true } matrix)
            return matrix.Groups[1].Value;
        return null;
    }

    // LerpPrimitiveColor: MathX.Lerp(colorX.Black, baseColor, 0.75 + rankLerp * 0.25). At 1 Lerp returns the base as is.
    private static Rgba LerpPrimitive(Rgba baseColor, float rankLerp)
    {
        var amount = 0.75f + rankLerp * 0.25f;
        if (amount >= 1f)
            return baseColor;
        return new Rgba(baseColor.R * amount, baseColor.G * amount, baseColor.B * amount, 1f);
    }

    // SharpZipLib's Crc32.Update(int) takes each character's low byte; ColorHSV.ToRGB turns the hue into the colour.
    private static Rgba Hue(string clrName)
    {
        var crc = Crc32(clrName);
        var hue = (crc & 0xFF) / 255f;
        var saturation = ((crc >> 8) & 0xFF) / 255f;
        var brightness = ((crc >> 16) & 0xFF) / 255f;
        return FromHsv(hue, 0.25f + (0.75f - 0.25f) * saturation, 0.25f + (1f - 0.25f) * brightness);
    }

    public static uint Crc32(string text)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var character in text)
        {
            crc ^= (uint)(character & 0xFF);
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static Rgba FromHsv(float hue, float saturation, float value)
    {
        var chroma = value * saturation;
        var second = chroma * (1f - MathF.Abs(Repeat(hue * 6f, 2f) - 1f));
        var offset = value - chroma;
        var (red, green, blue) = (int)(Repeat(hue, 1f) / (1f / 6f)) switch
        {
            0 => (chroma, second, 0f),
            1 => (second, chroma, 0f),
            2 => (0f, chroma, second),
            3 => (0f, second, chroma),
            4 => (second, 0f, chroma),
            5 => (chroma, 0f, second),
            _ => (0f, 0f, 0f),
        };
        return new Rgba(red + offset, green + offset, blue + offset, 1f);
    }

    // MathX.Repeat (Elements.Core MathX), unclamped as the engine has it.
    private static float Repeat(float value, float length) => value - MathF.Floor(value / length) * length;

    // The engine draws these on a node, where a dark grey reads; as text on a dark page it does not, so lift only as far as minimum needs.
    public static Rgba Legible(Rgba color, Rgba background, double minimum = 4.5)
    {
        const int Steps = 20;
        var toward = Luminance(background) < 0.5 ? 1f : 0f;
        var shown = color;
        for (var step = 0; step <= Steps && Contrast(shown, background) < minimum; step++)
        {
            var amount = step / (float)Steps;
            shown = new Rgba(color.R + (toward - color.R) * amount, color.G + (toward - color.G) * amount, color.B + (toward - color.B) * amount, color.A);
        }

        return shown;
    }

    public static double Contrast(Rgba first, Rgba second)
    {
        var (high, low) = (Luminance(first), Luminance(second));
        if (low > high)
            (high, low) = (low, high);
        return (high + 0.05) / (low + 0.05);
    }

    /// <summary>WCAG relative luminance of the sRGB channels.</summary>
    private static double Luminance(Rgba color)
    {
        static double Linear(float channel) => channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    public static Rgba? ParseHex(string? hex)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#' || !int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed))
            return null;
        return new Rgba(((packed >> 16) & 0xFF) / 255f, ((packed >> 8) & 0xFF) / 255f, (packed & 0xFF) / 255f, 1f);
    }
}
