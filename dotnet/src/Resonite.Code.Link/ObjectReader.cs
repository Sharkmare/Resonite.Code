using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;

namespace Resonite.Code.Link;

/// <summary>Writes every writable member, since a read cannot tell a default from a set value.</summary>
public sealed partial class ObjectReader
{
    private static readonly HashSet<string> VectorElements = ["bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double"];

    private readonly Catalog _catalog;
    private readonly string? _prefix;
    private readonly Dictionary<string, string> _textIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _memberOwners = new(StringComparer.Ordinal);
    private readonly HashSet<string> _referenced = new(StringComparer.Ordinal);
    private readonly HashSet<string> _treeIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CatalogComponent> _byEncoded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _typesByEncoded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CatalogNode> _nodesByEncoded = new(StringComparer.Ordinal);
    private readonly List<LiveGraph> _graphs = [];
    private readonly StringBuilder _text = new();
    private readonly Dictionary<string, string> _parents = new(StringComparer.Ordinal);
    private int _generated;

    private ObjectReader(Catalog catalog, string? prefix)
    {
        _catalog = catalog;
        _prefix = prefix;
        foreach (var component in catalog.Components.Values)
            _byEncoded.TryAdd(component.Encoded, component);
        foreach (var type in catalog.Types.Values)
            _typesByEncoded.TryAdd(type.Encoded, type.Name);
        foreach (var node in catalog.Nodes.Values)
            _nodesByEncoded.TryAdd(node.Encoded, node);
    }

    /// <summary>`prefix` is the push prefix, so the IDs a push made read back as the text's own ids.</summary>
    public static string Read(JsonObject slot, Catalog catalog, string? prefix = null) => Inspect(slot, catalog, prefix).Text;

    /// <summary>The text with what an edit needs to find its way back: the graphs read and the ids the text used.</summary>
    public static ReadResult Inspect(JsonObject slot, Catalog catalog, string? prefix = null)
    {
        var reader = new ObjectReader(catalog, prefix);
        reader.Collect(slot);
        reader.WriteSlot(slot, 0, "object");
        return reader.Result(slot);
    }

    private void Collect(JsonObject slot)
    {
        _treeIds.Add(Id(slot));
        foreach (var component in Array(slot, "components"))
            _treeIds.Add(Id(component));
        foreach (var (key, member) in slot)
            if (member is JsonObject field && field["id"] is { } memberId && key is not ("components" or "children" or "parent"))
                _memberOwners[memberId.GetValue<string>()] = Id(slot) + "\u0000" + SlotMemberName(key);
        foreach (var component in Array(slot, "components"))
        {
            if (component["members"] is JsonObject members)
                foreach (var (name, member) in members)
                {
                    if (member?["id"] is { } memberId)
                        _memberOwners[memberId.GetValue<string>()] = Id(component) + "\u0000" + name;
                    if (member?["elements"] is JsonArray elements)
                        for (var index = 0; index < elements.Count; index++)
                        {
                            if (elements[index] is { } element && element["$type"]?.GetValue<string>() != "syncObject" && element["id"] is { } elementId)
                                _memberOwners[elementId.GetValue<string>()] = Id(component) + "\u0000" + $"{name}[{index}]";
                            if (elements[index]?["members"] is JsonObject elementMembers)
                                foreach (var (inner, value) in elementMembers)
                                    if (value?["id"] is { } innerId)
                                        _memberOwners[innerId.GetValue<string>()] = Id(component) + "\u0000" + $"{name}[{index}].{inner}";
                        }
                }
            if (component["members"] is JsonObject referencing)
                foreach (var target in Targets(referencing))
                    _referenced.Add(_memberOwners.TryGetValue(target, out var owner) ? owner.Split('\u0000')[0] : target);
        }

        foreach (var child in Array(slot, "children"))
        {
            _parents[Id(child)] = Id(slot);
            Collect(child);
        }
    }

    private static IEnumerable<string> Targets(JsonNode node) => node switch
    {
        JsonObject { } reference when reference["$type"]?.GetValue<string>() == "reference" && reference["targetId"] is { } target => [target.GetValue<string>()],
        JsonObject container => container.Select(pair => pair.Value).OfType<JsonNode>().SelectMany(Targets),
        JsonArray items => items.OfType<JsonNode>().SelectMany(Targets),
        _ => [],
    };

    private static IEnumerable<JsonObject> Array(JsonObject owner, string key) => owner[key] is JsonArray items ? items.OfType<JsonObject>() : [];

    private static string Id(JsonObject element) => element["id"]!.GetValue<string>();

    private static string SlotMemberName(string key) => key switch
    {
        "isActive" => "Active",
        "isPersistent" => "Persistent",
        _ => char.ToUpperInvariant(key[0]) + key[1..],
    };

    private string TextId(string linkId)
    {
        if (_textIds.TryGetValue(linkId, out var known))
            return known;
        var own = _prefix is null ? null : ObjectPush.TextId(linkId, _prefix);
        return _textIds[linkId] = own ?? $"element_{++_generated}";
    }

    private string As(JsonObject element)
    {
        var id = Id(element);
        if (_referenced.Contains(id) || (_prefix is not null && ObjectPush.TextId(id, _prefix) is not null))
            return " as " + TextId(id);
        return "";
    }

    private void Line(int depth, string text) => _text.Append(new string(' ', depth * 2)).Append(text).Append('\n');

    private void WriteSlot(JsonObject slot, int depth, string keyword)
    {
        var name = slot["name"]?["value"]?.GetValue<string>() ?? "";
        Line(depth, $"{keyword} {Quote(name)}{As(slot)} {{");
        WriteSlotProperties(slot, depth + 1);
        foreach (var component in Array(slot, "components"))
            WriteComponent(component, depth + 1);
        foreach (var child in Array(slot, "children"))
        {
            if (ReadGraph(child) is { } graph)
                WriteGraph(graph, depth + 1);
            else
                WriteSlot(child, depth + 1, "slot");
        }

        Line(depth, "}");
    }

    private void WriteSlotProperties(JsonObject slot, int depth)
    {
        // ResoniteLink.Slot declares each field as its concrete Field_X type, so the JSON carries no "$type".
        foreach (var (name, (key, type, defaultValue)) in ObjectPush.SlotFields)
        {
            if (name == "Name" || slot[key] is not JsonObject field)
                continue;
            var typed = new JsonObject { ["$type"] = type, ["value"] = field["value"]?.DeepClone() };
            var text = Value(typed);
            var defaultText = Value(new JsonObject { ["$type"] = type, ["value"] = defaultValue?.DeepClone() });
            if (text is not null && text != defaultText)
                Line(depth, $"{name} = {text}");
        }
    }

    private void WriteComponent(JsonObject component, int depth)
    {
        var encoded = component["componentType"]?.GetValue<string>() ?? "";
        var (definition, typeText) = Decode(encoded);
        if (definition is null)
        {
            Line(depth, $"// {encoded}: not in the catalog");
            return;
        }

        var members = component["members"] as JsonObject ?? [];
        var written = new List<string>();
        var skipped = new List<string>();
        foreach (var (name, member) in definition.Members)
        {
            if (member.NonPersistent || member.Kind is MemberKind.Computed || members[name] is not JsonObject data)
                continue;
            var text = member.Kind switch
            {
                MemberKind.Field or MemberKind.List or MemberKind.Reference or MemberKind.ReferenceList or MemberKind.Drive
                    or MemberKind.Type or MemberKind.TypeList or MemberKind.Array or MemberKind.Struct or MemberKind.StructList or MemberKind.Dictionary or MemberKind.Playback => Value(data),
                _ => null,
            };
            if (text is null)
                skipped.Add(name);
            else
                written.Add($"{name} = {text}");
        }

        var header = typeText + As(component);
        if (written.Count == 0)
            Line(depth, header);
        else
        {
            Line(depth, header + " {");
            foreach (var line in written)
                Line(depth + 1, line);
            Line(depth, "}");
        }

        if (skipped.Count > 0)
            Line(depth, $"// {typeText}: not written by version 1: {string.Join(", ", skipped)}");
    }

    private (CatalogComponent? Definition, string Text) Decode(string encoded)
    {
        var open = encoded.IndexOf('<');
        var close = open < 0 ? -1 : MatchingClose(encoded, open);
        // a nested type carries its arguments on the declaring type: FieldDriveBase<float3>+Proxy
        var baseName = open < 0 ? encoded : encoded[..open] + encoded[(close + 1)..];
        if (!_byEncoded.TryGetValue(baseName, out var definition))
            return (null, encoded);
        var name = Catalog.KeyBaseName(definition.Name);
        if (open < 0)
            return (definition, name);
        var arguments = SplitArguments(encoded[(open + 1)..close]).Select(DecodeType);
        return (definition, $"{name}<{string.Join(", ", arguments)}>");
    }

    private string DecodeType(string encoded)
    {
        if (encoded.EndsWith('?'))
            return DecodeType(encoded[..^1]) + "?";
        if (_typesByEncoded.TryGetValue(encoded, out var name))
            return name;
        var (component, text) = Decode(encoded);
        return component is null ? encoded : text;
    }

    private static int MatchingClose(string text, int open)
    {
        var depth = 0;
        for (var index = open; index < text.Length; index++)
        {
            if (text[index] == '<')
                depth++;
            else if (text[index] == '>' && --depth == 0)
                return index;
        }

        return text.Length - 1;
    }

    private static List<string> SplitArguments(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '<')
                depth++;
            else if (text[index] == '>')
                depth--;
            else if (text[index] == ',' && depth == 0)
            {
                parts.Add(text[start..index]);
                start = index + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    /// <summary>Null when version 1 cannot write the value.</summary>
    private string? Value(JsonObject member)
    {
        var type = member["$type"]?.GetValue<string>() ?? "";
        if (type == "reference")
            return ReferenceText(member["targetId"]?.GetValue<string>());
        if (type == "list")
        {
            var items = (member["elements"] as JsonArray ?? []).OfType<JsonObject>().Select(Value).ToList();
            return items.Any(item => item is null) ? null : "[" + string.Join(", ", items) + "]";
        }

        if (type == "type")
            return member["type"]?.GetValue<string>() is { } encodedType ? $"typeof({DecodeType(encodedType)})" : "null";
        if (type == LinkValues.PlaybackType)
            return Block(Catalog.PlaybackMembers.Where(pair => member[LinkValues.PlaybackKey(pair.Key)] is not null)
                .Select(pair => (pair.Key, (JsonObject?)new JsonObject { ["$type"] = pair.Value.Type, ["value"] = member[LinkValues.PlaybackKey(pair.Key)]!.DeepClone() })),
                " = ", key => key);
        if (type == "syncObject")
            return Block((member["members"] as JsonObject ?? []).Select(pair => (pair.Key, pair.Value as JsonObject)), " = ", key => key);
        if (type.StartsWith("dictionary<", StringComparison.Ordinal))
            return Block((member["elements"] as JsonObject ?? []).Select(pair => (pair.Key, pair.Value as JsonObject)), ": ",
                key => type is "dictionary<enum>" ? key : type == "dictionary<string>" ? Quote(key) : key);
        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            var elementType = type[..^2];
            var values = (member["values"] as JsonArray ?? []).Select(element => Value(new JsonObject { ["$type"] = elementType, ["value"] = element?.DeepClone() })).ToList();
            return values.Any(item => item is null) ? null : "[" + string.Join(", ", values) + "]";
        }

        var value = member["value"];
        if (value is null)
            return type.EndsWith('?') || type is "string" or "Uri" or "enum?" ? "null" : null;
        if (type is "enum" or "enum?")
            return value.GetValue<string>().Replace(", ", " | ", StringComparison.Ordinal);
        var bare = type.TrimEnd('?');
        if (bare is "string" or "Uri")
            return Quote(value.GetValue<string>());
        if (bare == "bool")
            return value.GetValue<bool>() ? "true" : "false";
        if (value is JsonValue scalar && VectorElements.Contains(bare))
            return Number(scalar);
        if (value is not JsonObject parts)
            return null;
        if (bare is "floatQ" or "doubleQ" || IsVector(bare))
            return Constructor(bare, parts, ["x", "y", "z", "w"]);
        if (bare == "color")
            return Constructor(bare, parts, ["r", "g", "b", "a"]);
        if (bare == "colorX")
        {
            var channels = new[] { "r", "g", "b", "a" }.Select(channel => parts[channel] is JsonValue number ? Number(number) : "0");
            return $"colorX({string.Join(", ", channels)}, {parts["profile"]?.GetValue<string>()})";
        }

        return null;
    }

    /// <summary>A structure's members or a dictionary's entries, leaving out any the text cannot write.</summary>
    private string Block(IEnumerable<(string Key, JsonObject? Member)> entries, string separator, Func<string, string> keyText)
    {
        var written = entries
            .Where(entry => entry.Member is not null && entry.Member["$type"]?.GetValue<string>() != "empty")
            .Select(entry => (entry.Key, Text: Value(entry.Member!)))
            .Where(entry => entry.Text is not null)
            .Select(entry => keyText(entry.Key) + separator + entry.Text)
            .ToList();
        return written.Count == 0 ? "{}" : "{ " + string.Join(", ", written) + " }";
    }

    private static bool IsVector(string type) =>
        type.Length > 1 && type[^1] is '2' or '3' or '4' && VectorElements.Contains(type[..^1]);

    private static string Constructor(string type, JsonObject parts, string[] names)
    {
        var values = names.Where(parts.ContainsKey).Select(name => parts[name] is JsonValue part ? Number(part) : "0");
        return $"{type}({string.Join(", ", values)})";
    }

    private string? ReferenceText(string? targetId)
    {
        if (targetId is null)
            return "null";
        if (_memberOwners.TryGetValue(targetId, out var owner))
        {
            var parts = owner.Split('\u0000');
            return $"@{TextId(parts[0])}.{parts[1]}";
        }

        return _treeIds.Contains(targetId) ? "@" + TextId(targetId) : null;
    }


    private static string Number(JsonValue value)
    {
        if (value.TryGetValue<bool>(out var flag))
            return flag ? "true" : "false";
        if (value.TryGetValue<string>(out var named))
            return named;
        // Read through the JSON text, since a node built in memory may hold an int or decimal, not a double.
        var number = double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
        return number.ToString("R", CultureInfo.InvariantCulture);
    }

    private static string Quote(string text)
    {
        var quoted = new StringBuilder("\"");
        foreach (var character in text)
        {
            quoted.Append(character switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => $"\\u{(int)character:x4}",
                _ => character.ToString(),
            });
        }

        return quoted.Append('"').ToString();
    }
}
