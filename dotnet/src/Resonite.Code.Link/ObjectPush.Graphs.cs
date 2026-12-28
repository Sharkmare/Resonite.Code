using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Lowering;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

/// <summary>Where a node already sits in the session, or the IDs a new one is made with.</summary>
public sealed record NodeIdentity(string SlotId, string ComponentId, IReadOnlyDictionary<string, string> CompanionIds, string? ProxyId, bool Exists);

/// <summary>The IDs a graph is written under: the session's own for kept nodes, new ones for the rest.</summary>
public sealed record GraphIdentity(string SlotId, IReadOnlyDictionary<string, NodeIdentity> Nodes, (double X, double Y, double Z) PositionOffset);

/// <summary>Members an edit would set on a component the session already holds.</summary>
public sealed record ExistingWrite(string ComponentId, JsonObject Members);

/// <summary>Pushes a graph in the shape Slot.SaveObject writes for one the editor built (README.md).</summary>
public sealed partial class ObjectPush
{
    private const string FieldDriveProxy = "FieldDriveBase.Proxy";
    private const string ReferenceDriveProxy = "ReferenceDrive.Proxy";
    private const string GlobalReferenceType = "GlobalReference";
    private const string GlobalValueType = "GlobalValue";
    private const string HeldReference = "Reference";
    private const string HeldValue = "Value";

    private readonly Dictionary<GraphDeclaration, LayoutResult> _laidOut = [];
    private readonly List<ExistingWrite> _existingWrites = [];
    private readonly HashSet<(object Owner, string Member)> _drivenMembers = [];
    private int _graphs;

    private void LayOutGraphs(ObjectSlot slot, CheckResult checkResult)
    {
        foreach (var graph in slot.Graphs)
        {
            var layout = GraphLayout.LayOut(GraphLowering.Lower(graph, checkResult, _catalog, _model));
            _laidOut[graph] = layout;
            foreach (var target in layout.Graph.Nodes.Select(node => node.Content?.DriveTarget).OfType<ReferenceExpression>().Where(target => target.Members.Count > 0))
                if (_model.Elements.TryGetValue(target.Id, out var driven))
                    _drivenMembers.Add((Owner(driven), target.Members[0]));
            foreach (var reference in layout.Graph.Nodes.SelectMany(node => ContentReferences(node.Content)).Where(reference => reference.Members.Count > 0))
                if (_model.Elements.TryGetValue(reference.Id, out var element))
                    _referencedMembers.Add((Owner(element), reference.Members[0]));
        }

        foreach (var child in slot.Children)
            LayOutGraphs(child, checkResult);
    }

    private static IEnumerable<ReferenceExpression> ContentReferences(NodeContent? content)
    {
        if (content is null)
            yield break;
        foreach (var value in content.Members.Values)
        {
            if (value is ElementNodeValue element)
                yield return element.Reference;
            else if (value is GlobalNodeValue { Reference: { } global })
                yield return global;
        }

        if (content.DriveTarget is not null)
            yield return content.DriveTarget;
    }

    private void AddGraph(GraphDeclaration graph, LayoutResult layout, string parentSlotId, GraphIdentity? identity = null)
    {
        var graphSlot = identity?.SlotId ?? (graph.Id is null ? $"{_prefix}__graph{++_graphs}" : LinkId(graph.Id));
        if (identity is null)
            AddSlotOperation(graphSlot, parentSlotId, graph.Name);

        NodeIdentity IdentityOf(string nodeId)
        {
            if (identity is not null)
                return identity.Nodes[nodeId];
            var slot = $"{graphSlot}_{nodeId}";
            return new NodeIdentity(slot, slot + "_node", new Dictionary<string, string>(), null, false);
        }

        var pushedNodes = new List<PushedNode>();
        _pushedGraphs.Add(new PushedGraph(graph.Name, graphSlot, pushedNodes));
        var offset = identity?.PositionOffset ?? default;

        foreach (var node in layout.Graph.Nodes)
        {
            var nodeIdentity = IdentityOf(node.Id);
            if (!nodeIdentity.Exists)
            {
                var position = layout.Positions[node.Id];
                AddSlotOperation(nodeIdentity.SlotId, graphSlot, node.Name ?? FluxGraph.Family(node.Type),
                    (position.X + offset.X, position.Y + offset.Y, position.Z + offset.Z));
            }

            AddNodeComponent(node, layout.Graph, IdentityOf);

            var drives = node.Content is { } content && (content.DriveTarget is not null || content.DrivesCompanion is not null);
            pushedNodes.Add(new PushedNode(nodeIdentity.SlotId, EncodeNode(node.Type), drives ? EncodeProxy(node.Type) : null));
            if (drives)
                AddDriveProxy(node, layout.Graph, IdentityOf);
        }
    }

    private void AddSlotOperation(string slotId, string parentSlotId, string name, (double X, double Y, double Z)? position = null)
    {
        var data = new JsonObject
        {
            ["id"] = slotId,
            ["parent"] = LinkValues.Reference(parentSlotId),
            ["name"] = new JsonObject { ["$type"] = "string", ["value"] = name },
        };
        if (position is { } at)
            data["position"] = new JsonObject { ["$type"] = "float3", ["value"] = new JsonObject { ["x"] = at.X, ["y"] = at.Y, ["z"] = at.Z } };
        _operations.Add(new JsonObject { ["$type"] = "addSlot", ["data"] = data });
    }

    private static string CompanionId(NodeIdentity identity, string port) => identity.CompanionIds.GetValueOrDefault(port) ?? $"{identity.SlotId}_{port}";

    private void AddNodeComponent(FluxNode node, FluxGraph graph, Func<string, NodeIdentity> identityOf)
    {
        var identity = identityOf(node.Id);
        var componentId = identity.ComponentId;
        var members = new JsonObject();
        var deferred = new List<DeferredMember>();
        void Write(string name, Func<JsonObject> value)
        {
            _memberTargets.Clear();
            var written = value();
            WriteOrDefer(componentId, name, written, members, deferred);
        }

        foreach (var (port, value) in (node.Content ?? NodeContent.Empty).Members)
        {
            switch (value)
            {
                case LiteralNodeValue literal:
                    Write(port, () => LinkValues.Field(literal.Value, literal.Type, _catalog));
                    break;
                case ElementNodeValue element:
                    Write(port, () => ReferenceMember(element.Reference));
                    break;
                case GlobalNodeValue global:
                    AddCompanion(CompanionId(identity, port), identity.SlotId, global, identity.Exists);
                    members[port] = LinkValues.Reference(CompanionId(identity, port));
                    break;
            }
        }

        foreach (var read in graph.Reads.Where(read => read.Target == node.Id))
        {
            if (read.Shape == InputShape.ListElement)
                throw new LinkException($"{node.Type}.{read.TargetPort} is an element of a list port, which a push does not write yet");
            var source = identityOf(read.Source).ComponentId;
            Write(read.TargetPort, () => PortReference(source, read.SourceOutput));
        }

        foreach (var impulse in graph.Impulses.Where(impulse => impulse.Source == node.Id))
        {
            if (impulse.ListElement)
                throw new LinkException($"{node.Type}.{impulse.SourcePort} is an element of a list port, which a push does not write yet");
            var target = identityOf(impulse.Target).ComponentId;
            Write(impulse.SourcePort, () => PortReference(target, impulse.TargetOperation));
        }

        if (identity.Exists)
            _existingWrites.Add(new ExistingWrite(componentId, members));
        else
            AddComponentOperation(identity.SlotId, componentId, EncodeNode(node.Type), members);

        _deferred.AddRange(deferred);
    }

    private void AddDriveProxy(FluxNode node, FluxGraph graph, Func<string, NodeIdentity> identityOf)
    {
        var identity = identityOf(node.Id);
        var content = node.Content!;
        _memberTargets.Clear();
        JsonObject drive;
        if (content.DriveTarget is not null)
            drive = ReferenceMember(content.DriveTarget);
        else
        {
            var (drivenNodeId, port) = (content.DrivesCompanion!.NodeId, content.DrivesCompanion.Port);
            drive = LinkValues.Reference(CompanionMember(CompanionId(identityOf(drivenNodeId), port), graph.Nodes.Single(other => other.Id == drivenNodeId), port));
        }

        var proxyId = identity.ProxyId ?? identity.SlotId + "_drive";
        var proxyMembers = new JsonObject { ["Node"] = LinkValues.Reference(identity.ComponentId) };
        WriteOrDefer(proxyId, "Drive", drive, proxyMembers, _deferred);
        if (identity.Exists)
            _existingWrites.Add(new ExistingWrite(proxyId, proxyMembers));
        else
            AddComponentOperation(identity.SlotId, proxyId, EncodeProxy(node.Type), proxyMembers);
    }

    /// <summary>An output or operation gets its ID with its component, so the reference waits for the second batch.</summary>
    private JsonObject PortReference(string componentId, string? member)
    {
        if (member is null)
            return LinkValues.Reference(componentId);
        var placeholder = MemberId(componentId, member);
        _memberTargets.Add(new MemberTarget(placeholder, componentId, member));
        return LinkValues.Reference(placeholder);
    }

    private void AddCompanion(string companionId, string slotId, GlobalNodeValue global, bool exists)
    {
        var type = ParseTypeText(global.Type);
        var (family, held) = global.HoldsValue ? (GlobalValueType, HeldValue) : (GlobalReferenceType, HeldReference);
        var definition = _catalog.FindComponent(family, 1) ?? throw new LinkException($"the catalog has no component {family}<T>");
        _memberTargets.Clear();
        var value = global.HoldsValue
            ? LinkValues.Field(global.Value!, global.Type, _catalog)
            : global.Reference is null ? LinkValues.Reference(null) : ReferenceMember(global.Reference);
        value["id"] = MemberId(companionId, held);
        var members = new JsonObject();
        WriteOrDefer(companionId, held, value, members, _deferred);
        if (exists)
        {
            _existingWrites.Add(new ExistingWrite(companionId, members));
            return;
        }

        AddComponentOperation(slotId, companionId, Encode(new BoundComponent(definition, [type])), members);
    }

    private static string CompanionMember(string companionId, FluxNode node, string port) =>
        MemberId(companionId, node.Content!.Members[port] is GlobalNodeValue { HoldsValue: true } ? HeldValue : HeldReference);

    private string EncodeNode(string nodeType)
    {
        var (family, arguments) = TypeText.Split(nodeType);
        var node = _catalog.FindNode(family, arguments.Count) ?? throw new LinkException($"the catalog has no node {nodeType}");
        return WithArguments(node.Encoded, arguments.Select(argument => EncodeType(ParseTypeText(argument))).ToList());
    }

    private string EncodeProxy(string driveType)
    {
        var (family, arguments) = TypeText.Split(driveType);
        var proxyName = family == "ReferenceDrive" ? ReferenceDriveProxy : FieldDriveProxy;
        var proxy = _catalog.FindComponent(proxyName, arguments.Count) ?? throw new LinkException($"the catalog has no component {proxyName}<T>");
        return Encode(new BoundComponent(proxy, arguments.Select(ParseTypeText).ToList()));
    }

    private static TypeName ParseTypeText(string text)
    {
        var position = new SourcePosition(0, 0);
        var nullable = text.EndsWith('?');
        var (name, arguments) = TypeText.Split(nullable ? text[..^1] : text);
        return new TypeName(name, arguments.Select(ParseTypeText).ToList(), nullable, position);
    }
}
