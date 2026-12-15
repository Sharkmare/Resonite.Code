using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

/// <summary>A checked value as the ResoniteLink member JSON (ResoniteLink.Member's JsonDerivedType names and structs) that ResoniteLinkTranslator writes into a field.</summary>
public static partial class LinkValues
{
    [GeneratedRegex("^(bool|byte|sbyte|short|ushort|int|uint|long|ulong|float|double)([234])$")]
    private static partial Regex VectorName();

    private static readonly string[] Axes = ["x", "y", "z", "w"];
    private static readonly string[] Channels = ["r", "g", "b", "a"];

    /// <summary>The enum's Type.Name as ResoniteLink reads it back, so InteractionElement.ColorMode is ColorMode.</summary>
    private static string EngineEnumName(CatalogType enumType)
    {
        var name = string.IsNullOrEmpty(enumType.Encoded) ? enumType.Name : enumType.Encoded;
        var generic = name.IndexOf('<');
        if (generic >= 0)
            name = name[..generic];
        return name[(name.LastIndexOfAny(['.', '+', ']']) + 1)..];
    }

    public static JsonObject Field(Expression value, string typeName, Catalog catalog)
    {
        var nullable = typeName.EndsWith('?');
        var type = typeName.TrimEnd('?');
        if (catalog.FindType(type) is { Kind: TypeKind.Enum } enumType)
        {
            return new JsonObject
            {
                ["$type"] = nullable ? "enum?" : "enum",
                ["value"] = IsNull(value) ? null : EnumText(value),
                ["enumType"] = EngineEnumName(enumType),
            };
        }

        var linkType = type is "string" or "Uri" ? type : nullable ? type + "?" : type;
        return new JsonObject { ["$type"] = linkType, ["value"] = IsNull(value) ? null : Value(value, type) };
    }

    public static JsonObject Reference(string? targetId) => new() { ["$type"] = "reference", ["targetId"] = targetId };

    public static JsonObject List(IEnumerable<JsonObject> elements) => new() { ["$type"] = "list", ["elements"] = new JsonArray([.. elements]) };

    /// <summary>Field_Type: the engine's encoded name of the type, null for none.</summary>
    public static JsonObject TypeField(string? encoded) => new() { ["$type"] = "type", ["type"] = encoded };

    /// <summary>Array_T: "float3[]" with the element values, each as a field of that type would hold it.</summary>
    public static JsonObject Array(string elementType, IEnumerable<Expression> values, Catalog catalog) => new()
    {
        ["$type"] = elementType + "[]",
        ["values"] = new JsonArray([.. values.Select(value => Field(value, elementType, catalog)["value"]?.DeepClone())]),
    };

    public static JsonObject SyncObject(JsonObject members) => new() { ["$type"] = "syncObject", ["members"] = members };

    /// <summary>ResoniteLink.SyncPlayback: "playback" with play, loop, position and speed, each optional.</summary>
    public const string PlaybackType = "playback";

    public static string PlaybackKey(string member) => char.ToLowerInvariant(member[0]) + member[1..];

    /// <summary>A dictionary member: "dictionary&lt;int&gt;" for a value key, "dictionary&lt;enum&gt;" for an enum key, which WriteEnumDictionary checks against the encoded enum type.</summary>
    public static JsonObject Dictionary(string keyType, Catalog catalog, IEnumerable<(string Key, JsonObject Value)> elements)
    {
        var entries = new JsonObject();
        foreach (var (key, value) in elements)
            entries[key] = value;
        if (catalog.FindType(keyType) is { Kind: TypeKind.Enum } enumType)
            return new JsonObject { ["$type"] = "dictionary<enum>", ["enumType"] = enumType.Encoded, ["elements"] = entries };
        return new JsonObject { ["$type"] = $"dictionary<{keyType}>", ["elements"] = entries };
    }

    /// <summary>The engine's floatQ.Euler: degrees to radians, then FrooxEngine's own axis order (Elements.Core floatQ.EulerRad).</summary>
    public static double[] EulerQuaternion(double x, double y, double z)
    {
        const double degreesToRadians = Math.PI / 180;
        var half = (X: x * degreesToRadians * 0.5, Y: y * degreesToRadians * 0.5, Z: z * degreesToRadians * 0.5);
        double sinX = Math.Sin(half.X), sinY = Math.Sin(half.Y), sinZ = Math.Sin(half.Z);
        double cosX = Math.Cos(half.X), cosY = Math.Cos(half.Y), cosZ = Math.Cos(half.Z);
        return
        [
            cosY * sinX * cosZ + sinY * cosX * sinZ,
            sinY * cosX * cosZ - cosY * sinX * sinZ,
            cosY * cosX * sinZ - sinY * sinX * cosZ,
            cosY * cosX * cosZ + sinY * sinX * sinZ,
        ];
    }

    private static bool IsNull(Expression value) => value is LiteralExpression { Kind: LiteralKind.Null };

    private static string EnumText(Expression value) => value switch
    {
        NameExpression name => name.Name,
        BinaryExpression { Operator: "|" } flags => EnumText(flags.Left) + ", " + EnumText(flags.Right),
        _ => throw new LinkException($"an enum value is a name, not {value}"),
    };

    private static JsonNode Value(Expression value, string type)
    {
        if (type == "bool")
            return JsonValue.Create(((LiteralExpression)value).Value is true);
        if (type is "string" or "Uri")
            return JsonValue.Create((string)((LiteralExpression)value).Value!);
        if (type is "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong")
            return JsonValue.Create((decimal)((LiteralExpression)value).Value!);
        if (type is "float" or "double")
            return JsonValue.Create(Number(value));

        var call = value as CallExpression ?? throw new LinkException($"a {type} is written as a constructor, not {value}");
        var vector = VectorName().Match(type);
        if (vector.Success)
            return Components(call, Axes, vector.Groups[1].Value);
        if (type is "floatQ" or "doubleQ")
        {
            if (call.Type.Name != "euler")
                return Components(call, Axes, "double");
            var quaternion = EulerQuaternion(Number(call.Arguments[0].Value), Number(call.Arguments[1].Value), Number(call.Arguments[2].Value));
            var rotation = new JsonObject();
            for (var index = 0; index < 4; index++)
                rotation[Axes[index]] = type == "floatQ" ? (float)quaternion[index] : quaternion[index];
            return rotation;
        }

        if (type == "color")
            return Components(call, Channels, "double");
        if (type == "colorX")
        {
            var color = Components(call, Channels, "double");
            color["profile"] = ((NameExpression)call.Arguments[4].Value).Name;
            return color;
        }

        throw new LinkException($"ResoniteLink support for {type} values is not written yet");
    }

    private static JsonObject Components(CallExpression call, string[] names, string element)
    {
        var result = new JsonObject();
        for (var index = 0; index < names.Length && index < call.Arguments.Count; index++)
        {
            var literal = (LiteralExpression)call.Arguments[index].Value;
            result[names[index]] = element switch
            {
                "bool" => JsonValue.Create(literal.Value is true),
                "float" or "double" => JsonValue.Create(Number(literal)),
                _ => JsonValue.Create((decimal)literal.Value!),
            };
        }

        return result;
    }

    private static double Number(Expression value) => ((LiteralExpression)value).Value switch
    {
        decimal whole => (double)whole,
        double number => number,
        var other => Convert.ToDouble(other, CultureInfo.InvariantCulture),
    };
}

public sealed class LinkException(string message) : Exception(message);
