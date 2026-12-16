using System.Globalization;
using System.Text.Json.Nodes;
using Resonite.Code.Syntax;

namespace Resonite.Code.Ui;

/// <summary>A place in a ui block the lowering cannot write as the spec form, with why.</summary>
public sealed record UiProblem(SourcePosition Position, string Message);

/// <summary>A ui block written as the JSON spec UIX reads, with where each element and prop came from.</summary>
public sealed record LoweredUi(string Name, JsonObject Spec, UiSourceMap Map);

/// <summary>Where the parts of a lowered spec stand in the text, so a problem named by element finds its line.</summary>
public sealed class UiSourceMap
{
    private readonly Dictionary<string, SourcePosition> _byPath = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourcePosition> _byLabel = new(StringComparer.Ordinal);

    internal UiSourceMap(SourcePosition ui) => Ui = ui;

    public SourcePosition Ui { get; }

    internal void Add(string path, SourcePosition position) => _byPath[path] = position;

    internal void AddLabel(string label, SourcePosition position) => _byLabel.TryAdd(label, position);

    /// <summary>The place of a JSON path such as spec/children/0/props/size, or the ui block when unknown.</summary>
    public SourcePosition At(string path) => _byPath.GetValueOrDefault(path, Ui);

    /// <summary>The place of an element by the label a UIX reader gives it: its id, canvas, or type#N.</summary>
    public SourcePosition? ForLabel(string label) => _byLabel.TryGetValue(label, out var position) ? position : null;

    /// <summary>The place a reader's problem is about: the element it names, else the ui block.</summary>
    public SourcePosition ForProblem(string message)
    {
        const string Marker = "element '";
        int start = message.IndexOf(Marker, StringComparison.Ordinal);
        if (start >= 0)
        {
            int end = message.IndexOf('\'', start + Marker.Length);
            if (end > start && ForLabel(message[(start + Marker.Length)..end]) is { } position)
                return position;
        }

        return Ui;
    }
}

/// <summary>Turns a ui block into the spec JSON, the one form the UIX reader takes.</summary>
public static class UiLowering
{
    /// <summary>Appended to an element id to name the element's slot in the enclosing object.</summary>
    public const string SlotIdSuffix = "_slot";

    private const int MaxRepeatCopies = 2000;

    public static LoweredUi Lower(UiDeclaration ui, ICollection<UiProblem> problems)
    {
        var map = new UiSourceMap(ui.Position);
        var spec = new JsonObject { ["name"] = ui.Name };
        if (ui.Preset is not null)
            spec["stylePreset"] = ui.Preset;
        if (ui.Styles.Count > 0)
        {
            var sheets = new JsonObject();
            foreach (var sheet in ui.Styles)
            {
                if (!sheets.TryAdd(sheet.Name, StyleEntries(sheet.Entries, problems)))
                    problems.Add(new UiProblem(sheet.Position, $"the style sheet {sheet.Name} is written twice"));
                map.Add($"styles/{sheet.Name}", sheet.Position);
            }

            spec["styles"] = sheets;
        }

        if (ui.Roots.Count > 0)
            spec["spec"] = Element(ui.Roots[0], "spec", map, problems);
        new Labeler(map).Walk(ui.Roots.Count > 0 ? ui.Roots[0] : null);
        return new LoweredUi(ui.Name, spec, map);
    }

    private static JsonObject Element(UiElement element, string path, UiSourceMap map, ICollection<UiProblem> problems)
    {
        map.Add(path, element.Position);
        var node = new JsonObject { ["type"] = element.Type };
        if (element.Id is not null)
            node["id"] = element.Id;
        if (element.Props.Count > 0)
        {
            var props = new JsonObject();
            foreach (var prop in element.Props)
            {
                map.Add($"{path}/props/{prop.Name}", prop.Position);
                if (!props.TryAdd(prop.Name, Value(prop.Value, $"{element.Type} {prop.Name}", problems)))
                    problems.Add(new UiProblem(prop.Position, $"{prop.Name} is set twice on this {element.Type}"));
            }

            node["props"] = props;
        }

        if (element.Style is { } style)
            node["style"] = style.SheetName is not null ? JsonValue.Create(style.SheetName) : StyleEntries(style.Inline!, problems);
        if (element.Children.Count > 0)
        {
            var children = new JsonArray();
            for (int index = 0; index < element.Children.Count; index++)
                children.Add((JsonNode?)Element(element.Children[index], $"{path}/children/{index}", map, problems));
            node["children"] = children;
        }

        if (element.Bind is { } bind)
        {
            map.Add($"{path}/bind", bind.Position);
            node["bind"] = Bind(bind, problems);
        }

        if (element.Presses.Count > 0)
        {
            map.Add($"{path}/action", element.Presses[0].Position);
            var actions = element.Presses.Select(press => Press(press, problems)).ToList();
            node["action"] = actions.Count == 1 ? actions[0] : new JsonArray(actions.Select(action => (JsonNode?)action).ToArray());
        }

        return node;
    }

    private static JsonObject StyleEntries(IReadOnlyList<UiProp> entries, ICollection<UiProblem> problems)
    {
        var style = new JsonObject();
        foreach (var entry in entries)
        {
            string key = entry.Name == "use" ? "$use" : entry.Name;
            if (!style.TryAdd(key, Value(entry.Value, $"style {entry.Name}", problems)))
                problems.Add(new UiProblem(entry.Position, $"{entry.Name} is set twice in this style"));
        }

        return style;
    }

    private static JsonObject Bind(UiBind bind, ICollection<UiProblem> problems)
    {
        if (bind.Target is VariableExpression variable)
            return new JsonObject { ["dynvar"] = variable.Path };
        var (targetId, member) = Reference((ReferenceExpression)bind.Target);
        var node = new JsonObject { ["targetId"] = targetId };
        if (member is not null)
            node["member"] = member;
        return node;
    }

    private static JsonObject Press(UiPress press, ICollection<UiProblem> problems)
    {
        string kind = press.Verb switch
        {
            "toggle" => "toggleField",
            "set" => "setValue",
            "cycle" => "cycleValue",
            "edit" => "editColor",
            _ => "dynamicImpulse",
        };
        var action = new JsonObject { ["kind"] = kind };
        if (press.Target is not null)
        {
            var (targetId, member) = Reference(press.Target);
            action["targetId"] = targetId;
            if (member is not null)
                action["member"] = member;
        }

        if (press.Verb == "set")
            action["value"] = Value(press.Value!, "press set", problems);
        else if (press.Verb == "cycle")
        {
            if (press.Value is ListExpression)
                action["values"] = Value(press.Value, "press cycle", problems);
            else
                problems.Add(new UiProblem(press.Value!.Position, "press cycle takes a list: press cycle @id.Member = [a, b]"));
        }
        else if (press.Verb == "impulse" && press.Value is not null)
            action["tag"] = Value(press.Value, "press impulse", problems);

        var allowed = PressActions.KeysOf(kind)!;
        foreach (var entry in press.Options?.Entries ?? [])
        {
            if (!entry.IsAssignment || entry.Key is not NameExpression key)
            {
                problems.Add(new UiProblem(entry.Position, "a press option is written name = value"));
                continue;
            }

            if (!allowed.Contains(key.Name) || key.Name == "kind")
            {
                problems.Add(new UiProblem(entry.Position, $"press {press.Verb} has no option {key.Name}; options: {string.Join(", ", allowed.Where(name => name is not ("kind" or "targetId" or "member" or "value" or "values" or "tag")))}"));
                continue;
            }

            if (key.Name == "target")
            {
                if (entry.Value is ReferenceExpression slot && Reference(slot) is { Member: null } slotReference)
                    action["target"] = slotReference.TargetId;
                else
                    problems.Add(new UiProblem(entry.Position, "an impulse target is an element's slot: target = @id.slot"));
            }
            else if (!action.TryAdd(key.Name, Value(entry.Value, $"press {press.Verb} {key.Name}", problems)))
                problems.Add(new UiProblem(entry.Position, $"{key.Name} is set twice"));
        }

        return action;
    }

    /// <summary>@id.Member is "#id" with a member, and @id.slot.Member the element's slot: "#id:slot".</summary>
    internal static (string TargetId, string? Member) Reference(ReferenceExpression reference)
    {
        var members = reference.Members.ToList();
        string targetId = "#" + reference.Id;
        if (members.Count > 0 && members[0] == "slot")
        {
            targetId += ":slot";
            members.RemoveAt(0);
        }

        return (targetId, members.Count == 0 ? null : string.Join('.', members));
    }

    // Parsed, so the node reads as every numeric type the way the node of a JSON file does.
    private static JsonNode Number(string text) => JsonNode.Parse(text)!;

    internal static JsonNode? Value(Expression expression, string what, ICollection<UiProblem> problems)
    {
        switch (expression)
        {
            case LiteralExpression { Kind: LiteralKind.Boolean } literal:
                return JsonValue.Create((bool)literal.Value!);
            case LiteralExpression { Kind: LiteralKind.Integer } literal:
                return Number(((decimal)literal.Value!).ToString(CultureInfo.InvariantCulture));
            case LiteralExpression { Kind: LiteralKind.Number } literal:
                return Number(((double)literal.Value!).ToString("R", CultureInfo.InvariantCulture));
            case LiteralExpression { Kind: LiteralKind.String } literal:
                return JsonValue.Create((string)literal.Value!);
            case LiteralExpression { Kind: LiteralKind.Null }:
                return null;
            case UnaryExpression { Operator: "-", Operand: LiteralExpression { Kind: LiteralKind.Integer or LiteralKind.Number } number }:
                return Number("-" + (number.Kind == LiteralKind.Integer ? ((decimal)number.Value!).ToString(CultureInfo.InvariantCulture) : ((double)number.Value!).ToString("R", CultureInfo.InvariantCulture)));
            case ListExpression list:
                return new JsonArray(list.Items.Select(item => Value(item, what, problems)).ToArray());
            case BlockExpression block:
                var entries = new JsonObject();
                foreach (var entry in block.Entries)
                {
                    if (!entry.IsAssignment || entry.Key is not NameExpression key)
                        problems.Add(new UiProblem(entry.Position, $"{what}: a block entry is written name = value"));
                    else if (!entries.TryAdd(key.Name, Value(entry.Value, what, problems)))
                        problems.Add(new UiProblem(entry.Position, $"{what}: {key.Name} is set twice"));
                }

                return entries;
            default:
                problems.Add(new UiProblem(expression.Position, $"{what}: a ui value is a number, a string, true, false, null, a list or a {{ name = value }} block"));
                return null;
        }
    }

    // Reproduces the label a UIX reader gives each element, so a problem naming one finds its line.
    private sealed class Labeler(UiSourceMap map)
    {
        private int _auto;

        public void Walk(UiElement? root)
        {
            if (root is not null)
                Visit(root, root: true, tokens: null);
        }

        private void Visit(UiElement element, bool root, (string Name, int Index, int Count)? tokens)
        {
            if (element.Type == "repeat")
            {
                map.AddLabel($"repeat#{_auto++}", element.Position);
                VisitRepeat(element);
                return;
            }

            string? id = element.Id is null ? null : Expand(element.Id, tokens);
            string label = id ?? (root ? "canvas" : $"{element.Type}#{_auto++}");
            map.AddLabel(label, element.Position);
            foreach (var child in element.Children)
                Visit(child, root: false, tokens);
        }

        private void VisitRepeat(UiElement repeat)
        {
            int? count = Literal(repeat, "count");
            int start = Literal(repeat, "start") ?? 0;
            string name = repeat.Props.FirstOrDefault(prop => prop.Name == "var")?.Value is LiteralExpression { Kind: LiteralKind.String } text ? (string)text.Value! : "i";
            if (repeat.Children.Count != 1 || count is not (>= 0 and <= MaxRepeatCopies))
                return;
            for (int copy = 0; copy < count; copy++)
                Visit(repeat.Children[0], root: false, (name, start + copy, count.Value));
        }

        private static int? Literal(UiElement element, string key) =>
            element.Props.FirstOrDefault(prop => prop.Name == key)?.Value is LiteralExpression { Kind: LiteralKind.Integer } number && (decimal)number.Value! <= int.MaxValue ? (int)(decimal)number.Value! : null;

        private static string Expand(string text, (string Name, int Index, int Count)? tokens)
        {
            if (tokens is not { } repeat)
                return text;
            string countToken = repeat.Name == "i" ? "{n}" : "{" + repeat.Name + "N}";
            return text.Replace("{" + repeat.Name + "1}", (repeat.Index + 1).ToString(CultureInfo.InvariantCulture))
                .Replace("{" + repeat.Name + "}", repeat.Index.ToString(CultureInfo.InvariantCulture))
                .Replace(countToken, repeat.Count.ToString(CultureInfo.InvariantCulture));
        }
    }
}
