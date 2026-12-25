using Resonite.Code.Syntax;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;

namespace Resonite.Code.Link;

/// <summary>A node of a graph in the session: its slot, its node component and the companions that belong to it.</summary>
public sealed record LiveNode(string Key, string SlotId, string SlotName, JsonObject Slot, JsonObject Main, CatalogNode Definition, IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> CompanionIds, string? ProxyId);

/// <summary>A graph slot read back: the shape its nodes make and where each one sits in the session.</summary>
public sealed class LiveGraph(string slotId, string parentId, string name, string? textId, GraphShape shape, IReadOnlyDictionary<string, LiveNode> nodes, IReadOnlyList<string> problems)
{
    public string SlotId { get; } = slotId;

    public string ParentId { get; } = parentId;

    public string Name { get; } = name;

    public string? TextId { get; } = textId;

    public GraphShape Shape { get; } = shape;

    public IReadOnlyDictionary<string, LiveNode> Nodes { get; } = nodes;

    /// <summary>What the read could not carry into text, so the graph is not written.</summary>
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>The read-back text and what an edit needs to map it back onto the session.</summary>
public sealed record ReadResult(string Text, IReadOnlyList<LiveGraph> Graphs, IReadOnlyDictionary<string, string> LinkIdByTextId,
    IReadOnlyDictionary<string, string> MemberIdByPlaceholder);

public sealed partial class ObjectReader
{
    private const string GlobalReferenceName = "GlobalReference";
    private const string GlobalValueName = "GlobalValue";
    private static readonly string[] ProxyNames = ["FieldDriveBase.Proxy", "ReferenceDrive.Proxy"];

    private ReadResult Result(JsonObject root)
    {
        var linkIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (linkId, textId) in _textIds)
            linkIds.TryAdd(textId, linkId);
        var placeholders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (memberId, owner) in _memberOwners)
        {
            var parts = owner.Split('\u0000');
            placeholders[parts[0] + "." + parts[1]] = memberId;
        }

        return new ReadResult(_text.ToString(), _graphs, linkIds, placeholders);
    }

    private (CatalogNode? Node, IReadOnlyList<string> Arguments, string Type) DecodeNode(string encoded)
    {
        var open = encoded.IndexOf('<');
        var close = open < 0 ? -1 : MatchingClose(encoded, open);
        var baseName = open < 0 ? encoded : encoded[..open] + encoded[(close + 1)..];
        if (!_nodesByEncoded.TryGetValue(baseName, out var node))
            return (null, [], encoded);
        var name = Catalog.KeyBaseName(node.Name);
        if (open < 0)
            return (node, [], name);
        var arguments = SplitArguments(encoded[(open + 1)..close]).Select(DecodeType).ToList();
        return (node, arguments, $"{name}<{string.Join(",", arguments)}>");
    }

    private string ComponentFamily(JsonObject component) =>
        Decode(component["componentType"]?.GetValue<string>() ?? "").Definition is { } definition ? Catalog.KeyBaseName(definition.Name) : "";

    /// <summary>A slot whose children each hold a node component is a graph, and anything else is an ordinary slot.</summary>
    private LiveGraph? ReadGraph(JsonObject graphSlot)
    {
        var nodeSlots = Array(graphSlot, "children").ToList();
        if (nodeSlots.Count == 0 || Array(graphSlot, "components").Any())
            return null;

        var parts = new List<(JsonObject Slot, JsonObject Main, CatalogNode Definition, IReadOnlyList<string> Arguments, string Type)>();
        foreach (var slot in nodeSlots)
        {
            if (Array(slot, "children").Any())
                return null;
            var found = Array(slot, "components")
                .Select(component => (Component: component, Decoded: DecodeNode(component["componentType"]?.GetValue<string>() ?? "")))
                .FirstOrDefault(candidate => candidate.Decoded.Node is not null);
            if (found.Component is null)
                return null;
            parts.Add((slot, found.Component, found.Decoded.Node!, found.Decoded.Arguments, found.Decoded.Type));
        }

        var problems = new List<string>();
        var mainIds = parts.ToDictionary(part => Id(part.Main), part => Id(part.Main), StringComparer.Ordinal);
        var nodes = new Dictionary<string, LiveNode>(StringComparer.Ordinal);
        var companionPorts = new Dictionary<string, (string NodeKey, string Port)>(StringComparer.Ordinal);
        var shape = new GraphShape();
        foreach (var part in parts)
        {
            var key = Id(part.Main);
            var members = part.Main["members"] as JsonObject ?? [];
            var companions = new Dictionary<string, string>(StringComparer.Ordinal);
            var slotComponents = Array(part.Slot, "components").ToDictionary(Id, component => component, StringComparer.Ordinal);
            foreach (var port in part.Definition.References.Keys.Where(part.Definition.Globals.Contains))
                if (Target(members[port]) is { } companionId && slotComponents.ContainsKey(companionId))
                {
                    companions[port] = companionId;
                    companionPorts[companionId] = (key, port);
                }

            var proxy = Array(part.Slot, "components").FirstOrDefault(component => ProxyNames.Contains(ComponentFamily(component)));
            nodes[key] = new LiveNode(key, Id(part.Slot), part.Slot["name"]?["value"]?.GetValue<string>() ?? "", part.Slot, part.Main, part.Definition, part.Arguments,
                companions, proxy is null ? null : Id(proxy));
        }

        foreach (var part in parts)
        {
            var key = Id(part.Main);
            var live = nodes[key];
            var members = part.Main["members"] as JsonObject ?? [];
            var values = new Dictionary<string, ShapeValue>(StringComparer.Ordinal);
            var definition = part.Definition;

            ShapeRead? Wire(string port)
            {
                if (members[port] is not JsonObject member)
                    return null;
                if (member["$type"]?.GetValue<string>() == "empty")
                    return null;
                if (member["$type"]?.GetValue<string>() != "reference")
                {
                    problems.Add($"{part.Type}.{port} is not a plain wire");
                    return null;
                }

                if (Target(member) is not { } target)
                    return null;
                var (sourceKey, output) = Resolve(target, mainIds);
                if (sourceKey is null)
                {
                    problems.Add($"{part.Type}.{port} reads {target}, which is no node of this graph");
                    return null;
                }

                return new ShapeRead(sourceKey, output, key, port);
            }

            foreach (var port in definition.Inputs.Keys)
                if (Wire(port) is { } read)
                    shape.Reads.Add(read);
            foreach (var port in definition.References.Keys)
            {
                if (!definition.Globals.Contains(port))
                {
                    if (Wire(port) is { } read)
                        shape.Reads.Add(read);
                    continue;
                }

                if (!live.CompanionIds.TryGetValue(port, out var companionId))
                    continue;
                var companion = Array(live.Slot, "components").First(component => Id(component) == companionId);
                var companionMembers = companion["members"] as JsonObject ?? [];
                values[port] = ComponentFamily(companion) == GlobalValueName
                    ? new ShapeGlobal(null, companionMembers["Value"] as JsonObject)
                    : new ShapeGlobal(Target(companionMembers["Reference"]) is { } element ? ReferenceText(element) : null, null);
            }

            foreach (var port in definition.ImpulseOutputs)
            {
                if (members[port] is not JsonObject member || Target(member) is not { } target)
                    continue;
                var (targetKey, operation) = Resolve(target, mainIds);
                if (targetKey is null)
                    problems.Add($"{part.Type}.{port} fires {target}, which is no node of this graph");
                else
                    shape.Impulses.Add(new ShapeImpulse(key, port, targetKey, operation));
            }

            foreach (var name in definition.Members.Keys.Where(name => !name.StartsWith('_')))
            {
                if (members[name] is not JsonObject member)
                    continue;
                if (member["$type"]?.GetValue<string>() == "reference")
                {
                    if (Target(member) is { } element)
                        values[name] = new ShapeElement(ReferenceText(element) ?? element);
                }
                else
                    values[name] = new ShapeLiteral(member);
            }

            string? driveTarget = null;
            (string Node, string Port)? drivesCompanion = null;
            if (live.ProxyId is { } proxyId)
            {
                var proxy = Array(live.Slot, "components").First(component => Id(component) == proxyId);
                if (Target((proxy["members"] as JsonObject)?["Drive"]) is { } driven)
                {
                    var owner = _memberOwners.TryGetValue(driven, out var ownerAndName) ? ownerAndName.Split('\u0000')[0] : driven;
                    if (companionPorts.TryGetValue(owner, out var companionPort))
                        drivesCompanion = companionPort;
                    else
                        driveTarget = ReferenceText(driven);
                }
            }

            shape.Nodes.Add(new ShapeNode(key, part.Type, values, driveTarget, drivesCompanion));
        }

        var graphName = graphSlot["name"]?["value"]?.GetValue<string>() ?? "";
        var graph = new LiveGraph(Id(graphSlot), ParentOf(graphSlot), graphName, _prefix is not null ? ObjectPush.TextId(Id(graphSlot), _prefix) : null, shape, nodes, problems);
        _graphs.Add(graph);
        return graph;
    }

    private string ParentOf(JsonObject graphSlot) => _parents.GetValueOrDefault(Id(graphSlot), "");

    private static string? Target(JsonNode? member) =>
        member is JsonObject { } reference && reference["$type"]?.GetValue<string>() == "reference" ? reference["targetId"]?.GetValue<string>() : null;

    /// <summary>A node component whole, or one of its output or operation members by name.</summary>
    private (string? NodeKey, string? Member) Resolve(string targetId, IReadOnlyDictionary<string, string> mainIds)
    {
        if (mainIds.ContainsKey(targetId))
            return (targetId, null);
        if (_memberOwners.TryGetValue(targetId, out var owner))
        {
            var parts = owner.Split('\u0000');
            if (mainIds.ContainsKey(parts[0]))
                return (parts[0], parts[1]);
        }

        return (null, null);
    }

    private void WriteGraph(LiveGraph graph, int depth)
    {
        if (graph.Problems.Count > 0)
        {
            Line(depth, $"// graph {RcodeText.String(graph.Name)}: not written, since {string.Join("; ", graph.Problems)}");
            return;
        }

        var nodes = graph.Nodes.ToDictionary(pair => pair.Key, pair => new GraphNode(pair.Value.Definition, pair.Value.SlotName, pair.Value.Arguments), StringComparer.Ordinal);
        var lines = GraphText.Write(graph.Shape, nodes, field => Value(field));
        Line(depth, $"graph {RcodeText.String(graph.Name)}{(graph.TextId is null ? "" : " as " + graph.TextId)} {{");
        foreach (var line in lines)
            Line(depth + 1, line);
        Line(depth, "}");
    }
}
