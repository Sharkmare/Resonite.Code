using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;

namespace Resonite.Code.Ui;

/// <summary>A field a press action writes: the host's reference to it and the type it holds.</summary>
public sealed record PressField(object Reference, string ValueType);

/// <summary>Resolves the fields and slots an action names, and writes values Code does not.</summary>
public interface IPressTargets
{
    /// <summary>The field named by targetId and an optional member path, or a PressActionException saying why not.</summary>
    PressField Field(string targetId, string? member);

    /// <summary>The slot named by targetId, or a PressActionException saying why not.</summary>
    object Slot(string targetId);

    /// <summary>Code text for a value of the given type that Code does not write itself, or null.</summary>
    string? Literal(JsonNode value, string valueType) => null;
}

/// <summary>One component a press action attaches, its members in the order written.</summary>
public sealed record PressComponent(string Type, IReadOnlyList<KeyValuePair<string, object>> Members);

/// <summary>A press action the writer refuses, with every problem found.</summary>
public sealed class PressActionException(IReadOnlyList<string> problems) : Exception(string.Join("; ", problems))
{
    public PressActionException(string problem) : this([problem]) { }

    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>Writes the components that act on a button press: toggle, set, cycle, impulse and colour edit.</summary>
public static class PressActions
{
    public static readonly IReadOnlyList<string> Kinds = ["dynamicImpulse", "toggleField", "cycleValue", "setValue", "editColor"];

    private static readonly string[] ImpulseTagKeys = ["tag", "hoverEnterTag", "hoverLeaveTag", "hoverStayTag", "pressingTag", "releasedTag"];

    private static readonly Dictionary<string, string> ImpulseTagMembers = new(StringComparer.Ordinal)
    {
        ["tag"] = "PressedTag",
        ["hoverEnterTag"] = "HoverEnterTag",
        ["hoverLeaveTag"] = "HoverLeaveTag",
        ["hoverStayTag"] = "HoverStayTag",
        ["pressingTag"] = "PressingTag",
        ["releasedTag"] = "ReleasedTag",
    };

    private static readonly Dictionary<string, string[]> KeysByKind = new(StringComparer.Ordinal)
    {
        ["dynamicImpulse"] = ["kind", .. ImpulseTagKeys, "excludeDisabled", "target"],
        ["toggleField"] = ["kind", "targetId", "member"],
        ["cycleValue"] = ["kind", "targetId", "member", "values"],
        ["setValue"] = ["kind", "targetId", "member", "value"],
        ["editColor"] = ["kind", "targetId", "member", "alpha", "hdr", "continuous"],
    };

    /// <summary>The keys an action of this kind takes, or null for an unknown kind.</summary>
    public static IReadOnlyList<string>? KeysOf(string kind) => KeysByKind.GetValueOrDefault(kind);

    /// <summary>The components for one action object or an array of them, each action its own component.</summary>
    public static IReadOnlyList<PressComponent> Write(JsonNode action, IPressTargets targets, Catalog catalog, string label)
    {
        var components = new List<PressComponent>();
        var problems = new List<string>();
        var entries = action is JsonArray list ? list.ToList() : [action];
        for (int index = 0; index < entries.Count; index++)
        {
            string where = action is JsonArray ? $"element '{label}' action[{index}]" : $"element '{label}' action";
            try
            {
                components.Add(WriteOne(entries[index], targets, catalog, where));
            }
            catch (PressActionException failure)
            {
                problems.AddRange(failure.Problems.Select(problem => problem.StartsWith("element '", StringComparison.Ordinal) ? problem : $"{where}: {problem}"));
            }
        }
        return problems.Count == 0 ? components : throw new PressActionException(problems);
    }

    private static PressComponent WriteOne(JsonNode? action, IPressTargets targets, Catalog catalog, string where)
    {
        if (action is not JsonObject spec)
            throw new PressActionException($"{where} must be an object {{ kind, ... }}; kinds: {string.Join(", ", Kinds)}");
        string? kind = spec["kind"] is JsonValue kindValue && kindValue.GetValueKind() == JsonValueKind.String ? kindValue.GetValue<string>() : null;
        if (kind is null || !KeysByKind.TryGetValue(kind, out var allowed))
            throw new PressActionException($"{where} has unknown kind '{kind}'; kinds: {string.Join(", ", Kinds)}");
        if (spec.Select(entry => entry.Key).FirstOrDefault(key => !allowed.Contains(key)) is { } unknown)
            throw new PressActionException($"{where} ({kind}) has unknown key '{unknown}'; keys: {string.Join(", ", allowed)}");

        var component = kind switch
        {
            "dynamicImpulse" => Impulse(spec, targets, where),
            "toggleField" => Toggle(spec, targets, where),
            "cycleValue" => Cycle(spec, targets, catalog, where),
            "setValue" => SetValue(spec, targets, catalog, where),
            _ => EditColor(spec, targets, where),
        };
        Check(component, catalog, where);
        return component;
    }

    private static PressComponent Impulse(JsonObject spec, IPressTargets targets, string where)
    {
        var members = new List<KeyValuePair<string, object>>();
        foreach (var key in ImpulseTagKeys)
            if (spec[key] is { } tag && Text(tag, $"{where} {key}") is { Length: > 0 } tagText)
                members.Add(Member(ImpulseTagMembers[key], Literals.String(tagText)));
        if (members.Count == 0)
            throw new PressActionException($"{where} (dynamicImpulse) needs 'tag' (fired on press) or one of hoverEnterTag, hoverLeaveTag, hoverStayTag, pressingTag, releasedTag");
        if (spec["excludeDisabled"] is { } exclude)
            members.Add(Member("ExcludeDisabled", Literals.Bool(exclude, $"{where} excludeDisabled")));
        if (spec["target"] is { } target)
            members.Add(Member("Target", targets.Slot(Text(target, $"{where} target") ?? "")));
        return new PressComponent("ButtonDynamicImpulseTrigger", members);
    }

    private static PressComponent Toggle(JsonObject spec, IPressTargets targets, string where)
    {
        var field = TargetField(spec, targets, where);
        if (field.ValueType != "bool")
            throw new PressActionException($"{where} (toggleField) target is {field.ValueType}, needs a bool field; use 'cycleValue' with a values list or 'setValue' for other types");
        return new PressComponent("ButtonToggle", [Member("TargetValue", field.Reference)]);
    }

    private static PressComponent Cycle(JsonObject spec, IPressTargets targets, Catalog catalog, string where)
    {
        var field = TargetField(spec, targets, where);
        if (spec["values"] is not JsonArray { Count: > 0 } values)
            throw new PressActionException($"{where} (cycleValue) needs a non-empty 'values' array, each a {field.ValueType}");
        var written = values.Select((value, index) => Literals.Value(value ?? throw new PressActionException($"{where} values[{index}] is null"), field.ValueType, catalog, targets, $"{where} values[{index}]")).ToList();
        return new PressComponent($"ButtonValueCycle<{field.ValueType}>", [Member("TargetValue", field.Reference), Member("Values", $"[{string.Join(", ", written)}]")]);
    }

    private static PressComponent SetValue(JsonObject spec, IPressTargets targets, Catalog catalog, string where)
    {
        var field = TargetField(spec, targets, where);
        if (spec["value"] is not { } value)
            throw new PressActionException($"{where} (setValue) needs 'value', a {field.ValueType}");
        return new PressComponent($"ButtonValueSet<{field.ValueType}>", [Member("TargetValue", field.Reference), Member("SetValue", Literals.Value(value, field.ValueType, catalog, targets, $"{where} value"))]);
    }

    private static PressComponent EditColor(JsonObject spec, IPressTargets targets, string where)
    {
        var field = TargetField(spec, targets, where);
        if (field.ValueType != "colorX")
            throw new PressActionException($"{where} (editColor) target is {field.ValueType}, needs a colorX field");
        var members = new List<KeyValuePair<string, object>> { Member("Target", field.Reference) };
        foreach (var (key, member) in new[] { ("alpha", "Alpha"), ("hdr", "HDR"), ("continuous", "Continuous") })
            if (spec[key] is { } flag)
                members.Add(Member(member, Literals.Bool(flag, $"{where} {key}")));
        return new PressComponent("ButtonEditColorX", members);
    }

    private static PressField TargetField(JsonObject spec, IPressTargets targets, string where)
    {
        string? targetId = spec["targetId"] is { } id ? Text(id, $"{where} targetId") : null;
        if (string.IsNullOrEmpty(targetId))
            throw new PressActionException($"{where} needs 'targetId' (\"#specId\" of an element in this spec) and optionally 'member' (dotted member path)");
        string? member = spec["member"] is { } path ? Text(path, $"{where} member") : null;
        return targets.Field(targetId, member);
    }

    private static string? Text(JsonNode node, string what) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : throw new PressActionException($"{what} must be a string");

    private static KeyValuePair<string, object> Member(string name, object value) => new(name, value);

    private static void Check(PressComponent component, Catalog catalog, string where)
    {
        var (name, arguments) = TypeText.Split(component.Type);
        var definition = catalog.FindComponent(name, arguments.Count)
            ?? throw new PressActionException($"{where}: the catalog has no component {component.Type}");
        if (TypeArguments.Problem(TypeArguments.Of(definition), arguments, catalog) is { } problem)
            throw new PressActionException($"{where}: {component.Type}: {problem}");
        foreach (var (member, _) in component.Members)
            if (!definition.Members.ContainsKey(member))
                throw new PressActionException($"{where}: {component.Type} has no member {member}; members: {string.Join(", ", definition.Members.Keys)}");
    }
}

internal static class Literals
{
    public static string String(string text)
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
                < ' ' => $"\\u{(int)character:x4}",
                _ => character.ToString(),
            });
        return builder.Append('"').ToString();
    }

    public static string Bool(JsonNode node, string what) =>
        node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? (value.GetValue<bool>() ? "true" : "false")
            : throw new PressActionException($"{what} must be true or false");

    public static string Value(JsonNode node, string type, Catalog catalog, IPressTargets targets, string what)
    {
        var kind = node.GetValueKind();
        if (catalog.FindType(type) is { Kind: TypeKind.Enum } enumType)
        {
            if (kind == JsonValueKind.String && enumType.Values.FirstOrDefault(name => string.Equals(name, node.GetValue<string>(), StringComparison.OrdinalIgnoreCase)) is { } named)
                return named;
            throw new PressActionException($"{what}: {node.ToJsonString()} is not a value of {type}; values: {string.Join(", ", enumType.Values)}");
        }
        switch (type)
        {
            case "bool":
                return Bool(node, what);
            case "string":
                return String(kind == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString());
            case "float" or "double":
                return kind == JsonValueKind.Number ? Number(node) : throw new PressActionException($"{what}: a {type} is a number");
            case "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong":
                return kind == JsonValueKind.Number && Whole(node) is { } whole ? whole : throw new PressActionException($"{what}: a {type} is a whole number");
        }
        return type == "colorX" && ColorX(node) is { } color
            ? color
            : targets.Literal(node, type) ?? throw new PressActionException($"{what}: cannot write {node.ToJsonString()} as a {type}");
    }

    private static string Number(JsonNode node)
    {
        double value = node.GetValue<double>();
        if (!double.IsFinite(value))
            throw new PressActionException($"{node.ToJsonString()} is not a finite number");
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('E') ? value.ToString("0.###################", CultureInfo.InvariantCulture) : text;
    }

    private static string? Whole(JsonNode node)
    {
        double value = node.GetValue<double>();
        return Math.Truncate(value) == value ? value.ToString("0", CultureInfo.InvariantCulture) : null;
    }

    private static string? ColorX(JsonNode node)
    {
        const float byteToChannel = 1f / 255f;
        if (node is JsonValue text && text.GetValueKind() == JsonValueKind.String && text.GetValue<string>() is ['#', .. var hex]
            && hex.Length is 3 or 4 or 6 or 8 && hex.All(Uri.IsHexDigit))
        {
            if (hex.Length <= 4)
                hex = string.Concat(hex.Select(digit => $"{digit}{digit}"));
            var channels = new int[4] { 0, 0, 0, 255 };
            for (int index = 0; index < hex.Length / 2; index++)
                channels[index] = Convert.ToInt32(hex.Substring(index * 2, 2), 16);
            return $"colorX({string.Join(", ", channels.Select(channel => Channel(channel * byteToChannel)))}, sRGB)";
        }
        if (node is JsonArray { Count: 3 or 4 } parts && parts.All(part => part is JsonValue { } value && value.GetValueKind() == JsonValueKind.Number))
        {
            var values = parts.Select(part => Channel(part!.GetValue<float>())).ToList();
            if (values.Count == 3)
                values.Add("1");
            return $"colorX({string.Join(", ", values)}, sRGB)";
        }
        return null;
    }

    private static string Channel(float value)
    {
        string shortest = value.ToString("R", CultureInfo.InvariantCulture);
        return shortest.Contains('E') ? ((double)value).ToString("0.###################", CultureInfo.InvariantCulture) : shortest;
    }
}
