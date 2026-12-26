using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Layout;

namespace Resonite.Code.Link;

/// <summary>A node member's content, reduced so a built graph and a read-back one compare equal.</summary>
public abstract record ShapeValue
{
    public abstract string Canon { get; }
}

/// <summary>A constant member, as the ResoniteLink field a push writes.</summary>
public sealed record ShapeLiteral(JsonObject Field) : ShapeValue
{
    public override string Canon => "lit:" + GraphShape.CanonJson(Field);
}

/// <summary>A member pointing at an element of the object, as <c>@id.Member</c>.</summary>
public sealed record ShapeElement(string Text) : ShapeValue
{
    public override string Canon => "ref:" + Text;
}

/// <summary>A global port's companion, holding an element, a value or nothing.</summary>
public sealed record ShapeGlobal(string? ElementText, JsonObject? Field) : ShapeValue
{
    public override string Canon => "global:" + (ElementText ?? (Field is null ? "none" : GraphShape.CanonJson(Field)));
}

public sealed record ShapeNode(string Key, string Type, IReadOnlyDictionary<string, ShapeValue> Values, string? DriveTarget = null, (string Node, string Port)? DrivesCompanion = null)
{
    public string Family => FluxGraph.Family(Type);

    /// <summary>Everything about the node that is not a wire, as one string.</summary>
    public string Local => GraphShape.NormalType(Type) + "|" + string.Join(";", Values.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value.Canon))
        + "|" + DriveTarget + "|" + (DrivesCompanion is { } companion ? companion.Port : "");
}

public sealed record ShapeRead(string Source, string? Output, string Target, string Port);

public sealed record ShapeImpulse(string Source, string Port, string Target, string? Operation);

/// <summary>A graph as nodes with their content and the wires between them, independent of how it was made.</summary>
public sealed class GraphShape
{
    public List<ShapeNode> Nodes { get; } = [];

    public List<ShapeRead> Reads { get; } = [];

    public List<ShapeImpulse> Impulses { get; } = [];

    public static string NormalType(string type) => type.Replace(" ", "", StringComparison.Ordinal);

    /// <summary>Compact JSON with sorted keys, no ids and six digits, since floats travel as 32-bit.</summary>
    public static string CanonJson(JsonNode? node)
    {
        var text = new StringBuilder();
        WriteCanon(node, text);
        return text.ToString();
    }

    private static void WriteCanon(JsonNode? node, StringBuilder text, bool whole = false)
    {
        whole = LinkJson.IsWhole(node, whole);
        switch (node)
        {
            case null:
                text.Append("null");
                break;
            case JsonObject container:
                text.Append('{');
                foreach (var (key, child) in container.Where(pair => pair.Key != "id").OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    text.Append(key).Append(':');
                    WriteCanon(child, text, whole);
                    text.Append(',');
                }

                text.Append('}');
                break;
            case JsonArray items:
                text.Append('[');
                foreach (var child in items)
                {
                    WriteCanon(child, text, whole);
                    text.Append(',');
                }

                text.Append(']');
                break;
            case JsonValue value when value.TryGetValue<string>(out var word):
                text.Append('"').Append(word).Append('"');
                break;
            case JsonValue value when value.TryGetValue<bool>(out var flag):
                text.Append(flag ? "true" : "false");
                break;
            case JsonValue value when whole:
                text.Append(value.ToJsonString());
                break;
            case JsonValue value:
                var number = double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
                text.Append(number.ToString("G6", CultureInfo.InvariantCulture));
                break;
        }
    }

    /// <summary>The shape of a graph as the lowering and layout built it, which a push writes node for node.</summary>
    public static GraphShape FromFlux(FluxGraph graph, Catalog catalog)
    {
        var shape = new GraphShape();
        foreach (var node in graph.Nodes)
        {
            var values = new Dictionary<string, ShapeValue>(StringComparer.Ordinal);
            var content = node.Content ?? NodeContent.Empty;
            foreach (var (port, value) in content.Members)
            {
                values[port] = value switch
                {
                    LiteralNodeValue literal => new ShapeLiteral(LinkValues.Field(literal.Value, literal.Type, catalog)),
                    ElementNodeValue element => new ShapeElement(element.Reference.ToString()),
                    GlobalNodeValue global => new ShapeGlobal(global.Reference?.ToString(), global.HoldsValue ? LinkValues.Field(global.Value!, global.Type, catalog) : null),
                    _ => throw new LinkException($"{node.Type}.{port} holds a value the shape does not know"),
                };
            }

            shape.Nodes.Add(new ShapeNode(node.Id, node.Type, values, content.DriveTarget?.ToString(),
                content.DrivesCompanion is { } companion ? (companion.NodeId, companion.Port) : null));
        }

        foreach (var read in graph.Reads)
            shape.Reads.Add(new ShapeRead(read.Source, read.SourceOutput, read.Target, read.TargetPort));
        foreach (var impulse in graph.Impulses)
            shape.Impulses.Add(new ShapeImpulse(impulse.Source, impulse.SourcePort, impulse.Target, impulse.TargetOperation));
        return shape;
    }
}
