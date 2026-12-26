using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;

namespace Resonite.Code.Checking;

// The element types and their ranges are the engine primitives of `Coder<T>`.
public static partial class ValueShapes
{
    public static readonly IReadOnlyList<string> ColorProfiles = ["Linear", "sRGB", "sRGBAlpha"];

    /// <summary>Elements saved by `IEncodable.Save` under these keys, in constructor order (`TubePoint.Save`).</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Name, string Type)>> EncodableElements =
        new Dictionary<string, IReadOnlyList<(string Name, string Type)>>(StringComparer.Ordinal)
        {
            ["StripePoint"] = [("Position", "float3"), ("Rotation", "floatQ"), ("Width", "float")],
            ["TubePoint"] = [("Position", "float3"), ("Radius", "float")],
        };

    private static readonly Dictionary<string, (decimal Minimum, decimal Maximum)> IntegerRanges = new(StringComparer.Ordinal)
    {
        ["byte"] = (byte.MinValue, byte.MaxValue),
        ["sbyte"] = (sbyte.MinValue, sbyte.MaxValue),
        ["short"] = (short.MinValue, short.MaxValue),
        ["ushort"] = (ushort.MinValue, ushort.MaxValue),
        ["int"] = (int.MinValue, int.MaxValue),
        ["uint"] = (uint.MinValue, uint.MaxValue),
        ["long"] = (long.MinValue, long.MaxValue),
        ["ulong"] = (ulong.MinValue, ulong.MaxValue),
    };

    [GeneratedRegex("^(bool|byte|sbyte|short|ushort|int|uint|long|ulong|float|double)([234])$")]
    private static partial Regex VectorName();

    public static bool IsValueTypeName(string name, Catalog catalog)
    {
        var bare = name.TrimEnd('?');
        if (catalog.FindType(bare) is { } known)
            return known.Kind is TypeKind.Value or TypeKind.Enum;
        return IsScalar(bare) || VectorName().IsMatch(bare) || bare is "floatQ" or "doubleQ" or "colorX" or "color";
    }

    public static bool IsKnownType(string name, Catalog catalog)
    {
        var bare = name.TrimEnd('?');
        return catalog.FindType(bare) is not null || IsValueTypeName(bare, catalog) || catalog.FindComponent(Catalog.KeyBaseName(bare), ArgumentCount(bare)) is not null;
    }

    // Null when the value fits, otherwise what is wrong in words.
    public static string? Check(Expression value, string typeName, Catalog catalog)
    {
        var nullable = typeName.EndsWith('?');
        var type = typeName.TrimEnd('?');
        if (value is LiteralExpression { Kind: LiteralKind.Null })
            return nullable || type is "string" or "Uri" ? null : $"a {type} cannot be null";

        if (catalog.FindType(type) is { Kind: TypeKind.Enum } enumType)
            return CheckEnum(value, enumType);
        if (type == "bool")
            return value is LiteralExpression { Kind: LiteralKind.Boolean } ? null : "a bool is written true or false";
        if (IntegerRanges.TryGetValue(type, out var range))
            return CheckInteger(value, type, range);
        if (type is "float" or "double")
            return CheckReal(value, type);
        if (type is "string" or "Uri")
            return value is LiteralExpression { Kind: LiteralKind.String } ? null : $"a {type} is written as a string";

        var vector = VectorName().Match(type);
        if (vector.Success)
            return CheckConstructor(value, type, int.Parse(vector.Groups[2].Value), vector.Groups[1].Value, catalog);
        if (type is "floatQ" or "doubleQ")
        {
            var element = type == "floatQ" ? "float" : "double";
            if (value is CallExpression { Type.Name: "euler" })
                return CheckConstructor(value, "euler", 3, element, catalog);
            return CheckConstructor(value, type, 4, element, catalog, $"a {type} is written {type}(x, y, z, w) or euler(x, y, z)");
        }

        if (type == "color")
            return CheckConstructor(value, "color", 4, "float", catalog);
        if (type == "colorX")
            return CheckColorX(value, catalog);
        return $"version 1 cannot write a {type} value";
    }

    public static string Example(string type)
    {
        var vector = VectorName().Match(type);
        if (vector.Success)
        {
            var count = int.Parse(vector.Groups[2].Value);
            return $"{type}({string.Join(", ", Enumerable.Repeat(vector.Groups[1].Value == "bool" ? "false" : "0", count))})";
        }

        return type switch
        {
            "floatQ" or "doubleQ" => $"{type}(0, 0, 0, 1)",
            "colorX" => "colorX(1, 1, 1, 1, sRGB)",
            "color" => "color(1, 1, 1, 1)",
            _ => type,
        };
    }

    private static bool IsScalar(string type) => IntegerRanges.ContainsKey(type) || type is "bool" or "float" or "double" or "string" or "Uri";

    private static int ArgumentCount(string name) => name.Contains('<') ? name.Count(character => character == ',') + 1 : 0;

    private static string? CheckEnum(Expression value, CatalogType enumType)
    {
        var names = new List<NameExpression>();
        if (!CollectFlags(value, names))
            return $"an enum is written as the name of one of its values: {string.Join(", ", enumType.Values)}";
        if (names.Count > 1 && !enumType.Flags)
            return $"{enumType.Name} is not a flags enum and takes one value";
        var unknown = names.FirstOrDefault(name => !enumType.Values.Contains(name.Name));
        return unknown is null ? null : $"{enumType.Name} has no value {unknown.Name}; it has {string.Join(", ", enumType.Values)}";
    }

    private static bool CollectFlags(Expression value, List<NameExpression> names)
    {
        switch (value)
        {
            case NameExpression name:
                names.Add(name);
                return true;
            case BinaryExpression { Operator: "|" } flags:
                return CollectFlags(flags.Left, names) && CollectFlags(flags.Right, names);
            default:
                return false;
        }
    }

    private static string? CheckInteger(Expression value, string type, (decimal Minimum, decimal Maximum) range)
    {
        if (value is not LiteralExpression { Kind: LiteralKind.Integer, Value: decimal whole })
            return $"a {type} is written as a whole number";
        return whole < range.Minimum || whole > range.Maximum ? $"{whole} is outside the range of a {type}" : null;
    }

    private static string? CheckReal(Expression value, string type)
    {
        switch (value)
        {
            case LiteralExpression { Kind: LiteralKind.Number, Value: double number } when type == "float" && !float.IsFinite((float)number):
                return string.Create(CultureInfo.InvariantCulture, $"{number} is past the range of a float");
            case LiteralExpression { Kind: LiteralKind.Integer or LiteralKind.Number }:
                return null;
            default:
                return $"a {type} is written as a number";
        }
    }

    public static string? LiteralType(LiteralExpression literal) => literal.Kind switch
    {
        LiteralKind.Boolean => "bool",
        LiteralKind.String => "string",
        LiteralKind.Integer => (decimal)literal.Value! switch
        {
            >= int.MinValue and <= int.MaxValue => "int",
            >= long.MinValue and <= long.MaxValue => "long",
            > 0 => "ulong",
            _ => "double",
        },
        LiteralKind.Number => CheckReal(literal, "float") is null ? "float" : "double",
        _ => null,
    };

    // Each literal of a value that a float or double holds only rounded.
    public static IEnumerable<(SourcePosition Position, string Message)> Roundings(Expression value, string typeName)
    {
        var type = typeName.TrimEnd('?');
        if (value is CallExpression call)
        {
            var vector = VectorName().Match(type);
            var element = vector.Success ? vector.Groups[1].Value : type == "doubleQ" ? "double" : "float";
            return call.Arguments.SelectMany(argument => argument.Value is LiteralExpression ? Roundings(argument.Value, element) : []);
        }

        return value is LiteralExpression literal && type is "float" or "double" && Rounding(literal, type) is { } message
            ? [(literal.Position, message)]
            : [];
    }

    private static string? Rounding(LiteralExpression literal, string type)
    {
        if (literal.RoundedAway is { } tiny)
            return $"a {type} holds {tiny} as 0";
        switch (literal.Value)
        {
            case decimal whole:
                var held = new BigInteger(type == "float" ? (float)whole : (double)whole);
                return held == new BigInteger(whole) ? null : string.Create(CultureInfo.InvariantCulture, $"a {type} holds {whole} as {held}");
            case double number when type == "float" && number != 0 && (float)number == 0:
                return string.Create(CultureInfo.InvariantCulture, $"a float holds {number} as 0");
            default:
                return null;
        }
    }

    private static string? CheckConstructor(Expression value, string name, int count, string element, Catalog catalog, string? expected = null)
    {
        expected ??= $"a {name} is written {name}({string.Join(", ", Enumerable.Range(0, count).Select(index => "xyzw"[Math.Min(index, 3)].ToString()))})";
        if (value is not CallExpression call || call.Type.Name != name || call.Type.Arguments.Count != 0)
            return expected;
        if (call.Arguments.Count != count || call.Arguments.Any(argument => argument.Name is not null))
            return expected;
        foreach (var argument in call.Arguments)
            if (Check(argument.Value, element, catalog) is { } problem)
                return $"in {name}(...): {problem}";
        return null;
    }

    private static string? CheckColorX(Expression value, Catalog catalog)
    {
        const string expected = "a colorX is written colorX(r, g, b, a, profile) with the profile Linear, sRGB or sRGBAlpha";
        if (value is not CallExpression { Type.Name: "colorX" } call || call.Arguments.Count != 5 || call.Arguments.Any(argument => argument.Name is not null))
            return expected;
        for (var index = 0; index < 4; index++)
            if (Check(call.Arguments[index].Value, "float", catalog) is { } problem)
                return $"in colorX(...): {problem}";
        return call.Arguments[4].Value is NameExpression profile && ColorProfiles.Contains(profile.Name) ? null : expected;
    }
}
