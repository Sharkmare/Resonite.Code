using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.Syntax;

namespace Resonite.Code.Ui;

/// <summary>A spec the ui text cannot hold, with the place in it.</summary>
public sealed class UiPrintException(string message) : Exception(message);

/// <summary>Writes a UIX spec as a ui block, the inverse of lowering for every spec the text can hold.</summary>
public static class UiPrinter
{
    private const string DefaultName = "UIX";
    private const string Indent = "  ";
    private static readonly string[] ElementKeys = ["type", "id", "props", "style", "children", "bind", "action"];

    public static string Print(JsonObject spec)
    {
        var text = new StringBuilder();
        string name = NameOf(spec);
        text.Append("ui ").Append(Name(name));
        if (spec["stylePreset"] is { } preset)
            text.Append(" preset ").Append(preset.GetValue<string>());
        text.AppendLine(" {");
        if (spec["styles"] is JsonObject sheets && sheets.Count > 0)
        {
            text.AppendLine(Indent + "styles {");
            foreach (var (sheetName, sheet) in sheets)
                text.AppendLine($"{Indent}{Indent}{Name(sheetName)} {{ {Entries(sheet as JsonObject ?? throw new UiPrintException($"styles.{sheetName} is not an object"))} }}");
            text.AppendLine(Indent + "}");
        }

        if (spec["spec"] is JsonObject root)
            Element(text, root, 1);
        text.AppendLine("}");
        return text.ToString().ReplaceLineEndings("\n");
    }

    private static string NameOf(JsonObject spec)
    {
        if (spec["name"] is JsonValue name && name.GetValueKind() == JsonValueKind.String)
            return name.GetValue<string>();
        return spec["spec"]?["props"]?["name"] is JsonValue canvasName && canvasName.GetValueKind() == JsonValueKind.String ? canvasName.GetValue<string>() : DefaultName;
    }

    private static void Element(StringBuilder text, JsonObject element, int depth)
    {
        string pad = string.Concat(Enumerable.Repeat(Indent, depth));
        foreach (var (key, _) in element)
            if (!ElementKeys.Contains(key))
                throw new UiPrintException($"an element has the key '{key}', which the ui text does not hold; keys: {string.Join(", ", ElementKeys)}");
        string type = element["type"] is JsonValue typeValue && typeValue.GetValueKind() == JsonValueKind.String ? typeValue.GetValue<string>() : throw new UiPrintException("an element has no type");
        text.Append(pad).Append(type);
        if (element["id"] is JsonValue id)
            text.Append(" as ").Append(Name(id.GetValue<string>()));
        if (element["style"] is { } style)
            text.Append(" style ").Append(style is JsonObject inline ? $"{{ {Entries(inline)} }}" : Name(style.GetValue<string>()));
        var props = element["props"] as JsonObject;
        var children = element["children"] as JsonArray;
        var actions = Actions(element["action"]);
        bool hasBody = props is { Count: > 0 } || children is { Count: > 0 } || element["bind"] is not null || actions.Count > 0;
        if (!hasBody)
        {
            text.AppendLine();
            return;
        }

        text.AppendLine(" {");
        foreach (var (propName, value) in props ?? [])
            text.AppendLine($"{pad}{Indent}{propName} = {Value(value)}");
        if (element["bind"] is JsonObject bind)
            text.AppendLine($"{pad}{Indent}bind {Bind(bind)}");
        foreach (var action in actions)
            text.AppendLine($"{pad}{Indent}press {Press(action)}");
        foreach (var child in children ?? [])
            Element(text, child as JsonObject ?? throw new UiPrintException("a child is not an object"), depth + 1);
        text.AppendLine(pad + "}");
    }

    private static List<JsonObject> Actions(JsonNode? action) => action switch
    {
        null => [],
        JsonArray list => list.Select(entry => entry as JsonObject ?? throw new UiPrintException("an action is not an object")).ToList(),
        JsonObject single => [single],
        _ => throw new UiPrintException("action is an object or a list of them"),
    };

    private static string Bind(JsonObject bind)
    {
        if (bind["dynvar"] is JsonValue dynvar)
        {
            string path = dynvar.GetValue<string>();
            return "$" + (path.All(Lexer.IsPathCharacter) ? path : Literals.String(path));
        }

        return Reference(bind);
    }

    private static string Reference(JsonObject node)
    {
        string target = node["targetId"] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : throw new UiPrintException("a field is named by targetId");
        string member = node["member"] is JsonValue memberValue ? memberValue.GetValue<string>() : "";
        return SlotAwareReference(target) + (member.Length > 0 ? "." + member : "");
    }

    private static string SlotAwareReference(string target)
    {
        if (!target.StartsWith('#'))
            throw new UiPrintException($"targetId '{target}' names a field of a live world; the ui text names elements by id");
        string id = target[1..];
        bool slot = id.EndsWith(":slot", StringComparison.Ordinal);
        if (slot)
            id = id[..^":slot".Length];
        if (!id.All(Lexer.IsIdentifierPart))
            throw new UiPrintException($"the element id '{id}' is not a name the ui text can reference");
        return "@" + id + (slot ? ".slot" : "");
    }

    private static string Press(JsonObject action)
    {
        string kind = action["kind"] is JsonValue kindValue ? kindValue.GetValue<string>() : throw new UiPrintException("an action has no kind");
        string field = action["targetId"] is null ? "" : Reference(action);
        var rest = action.Where(entry => entry.Key is not ("kind" or "targetId" or "member" or "value" or "values" or "tag")).ToList();
        string options = rest.Count == 0 ? "" : " { " + string.Join("; ", rest.Select(entry => $"{entry.Key} = {(entry.Key == "target" ? SlotAwareReference(entry.Value!.GetValue<string>()) : Value(entry.Value))}")) + " }";
        return kind switch
        {
            "toggleField" => $"toggle {field}{Only(options, rest)}",
            "setValue" => $"set {field} = {Value(action["value"])}{Only(options, rest)}",
            "cycleValue" => $"cycle {field} = {Value(action["values"])}{Only(options, rest)}",
            "editColor" => $"edit {field}{options}",
            "dynamicImpulse" => "impulse" + (action["tag"] is { } tag ? " " + Value(tag) : "") + options,
            _ => throw new UiPrintException($"an action has kind '{kind}', which the ui text does not hold"),
        };
    }

    private static string Only(string options, List<KeyValuePair<string, JsonNode?>> rest) =>
        rest.Count == 0 ? "" : throw new UiPrintException($"this action takes no option, and has {string.Join(", ", rest.Select(entry => entry.Key))}");

    private static string Entries(JsonObject entries) =>
        string.Join("; ", entries.Select(entry => $"{(entry.Key == "$use" ? "use" : Key(entry.Key))} = {Value(entry.Value)}"));

    private static string Key(string key) =>
        key.Length > 0 && Lexer.IsIdentifierStart(key[0]) && key.All(Lexer.IsIdentifierPart) ? key : throw new UiPrintException($"the key '{key}' is not a name the ui text can write");

    private static string Name(string name) =>
        name.Length > 0 && Lexer.IsIdentifierStart(name[0]) && name.All(Lexer.IsIdentifierPart) && !Lexer.Keywords.Contains(name) ? name : Literals.String(name);

    private static string Value(JsonNode? node) => node switch
    {
        null => "null",
        JsonArray list => "[" + string.Join(", ", list.Select(Value)) + "]",
        JsonObject block => "{ " + string.Join("; ", block.Select(entry => $"{Key(entry.Key)} = {Value(entry.Value)}")) + " }",
        JsonValue value when value.GetValueKind() == JsonValueKind.String => Literals.String(value.GetValue<string>()),
        JsonValue value => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number ? value.ToJsonString() : throw new UiPrintException("a value is not a number, string or boolean"),
        _ => throw new UiPrintException("a value the ui text cannot hold"),
    };
}
