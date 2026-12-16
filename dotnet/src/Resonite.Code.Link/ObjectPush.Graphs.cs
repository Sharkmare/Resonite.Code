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
        {
            _operations.Add(new JsonObject
            {
                ["$type"] = "addSlot",
                ["data"] = new JsonObject
                {
                    ["id"] = graphSlot,
                    ["parent"] = LinkValues.Reference(parentSlotId),
                    ["name"] = new JsonObject { ["$type"] = "string", ["value"] = graph.Name },
                },
            });
        }

        NodeIdentity IdentityOf(string nodeId)
        {
            if (identity is not null)
                return identity.Nodes[nodeId];
            var slot = $"{graphSlot}_{nodeId}";
            return new NodeIdentity(slot, slot + "_node", new Dictionary<string, string>(), null, false);
        }

        var pushedNodes = new List<PushedNode>();
        _pushedGraphs.Add(new PushedGraph(graph.Name, graphSlot, pushedNodes));
        string NodeComponent(string nodeId) => IdentityOf(nodeId).ComponentId;
        string CompanionOf(string nodeId, string port) => IdentityOf(nodeId).CompanionIds.GetValueOrDefault(port) ?? $"{IdentityOf(nodeId).SlotId}_{port}";

        foreach (var node in layout.Graph.Nodes)
        {
            var nodeIdentity = IdentityOf(node.Id);
            var slotId = nodeIdentity.SlotId;
            var position = layout.Positions[node.Id];
            var offset = identity?.PositionOffset ?? default;
            if (!nodeIdentity.Exists)
            {
                _operations.Add(new JsonObject
                {
                    ["$type"] = "addSlot",
                    ["data"] = new JsonObject
                    {
                        ["id"] = slotId,
                        ["parent"] = LinkValues.Reference(graphSlot),
                        ["name"] = new JsonObject { ["$type"] = "string", ["value"] = node.Name ?? FluxGraph.Family(node.Type) },
                        ["position"] = new JsonObject
                        {
                            ["$type"] = "float3",
                            ["value"] = new JsonObject { ["x"] = position.X + offset.X, ["y"] = position.Y + offset.Y, ["z"] = position.Z + offset.Z },
                        },
                    },
                });
            }

            var componentId = NodeComponent(node.Id);
            var members = new JsonObject();
            var deferred = new List<DeferredMember>();
            void Write(string name, Func<JsonObject> value)
            {
                _memberTargets.Clear();
                var written = value();
                if (_memberTargets.Count > 0)
                    deferred.Add(new DeferredMember(componentId, name, written, [.. _memberTargets]));
                else
                    members[name] = written;
            }

            var content = node.Content ?? NodeContent.Empty;
            foreach (var (port, value) in content.Members)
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
                        AddCompanion(CompanionOf(node.Id, port), slotId, global, nodeIdentity.Exists);
                        members[port] = LinkValues.Reference(CompanionOf(node.Id, port));
                        break;
                }
            }

            foreach (var read in layout.Graph.Reads.Where(read => read.Target == node.Id))
            {
                if (read.Shape == InputShape.ListElement)
                    throw new LinkException($"{node.Type}.{read.TargetPort} is an element of a list port, which a push does not write yet");
                var source = NodeComponent(read.Source);
                Write(read.TargetPort, () => PortReference(source, read.SourceOutput));
            }

            foreach (var impulse in layout.Graph.Impulses.Where(impulse => impulse.Source == node.Id))
            {
                if (impulse.ListElement)
                    throw new LinkException($"{node.Type}.{impulse.SourcePort} is an element of a list port, which a push does not write yet");
                var target = NodeComponent(impulse.Target);
                Write(impulse.SourcePort, () => PortReference(target, impulse.TargetOperation));
            }

            if (nodeIdentity.Exists)
                _existingWrites.Add(new ExistingWrite(componentId, members));
            else
            {
                _operations.Add(new JsonObject
                {
                    ["$type"] = "addComponent",
                    ["containerSlotId"] = slotId,
                    ["data"] = new JsonObject { ["id"] = componentId, ["componentType"] = EncodeNode(node.Type), ["members"] = members },
                });
            }

            _deferred.AddRange(deferred);

            var drives = content.DriveTarget is not null || content.DrivesCompanion is not null;
            pushedNodes.Add(new PushedNode(slotId, EncodeNode(node.Type), drives ? EncodeProxy(node.Type) : null));
            if (drives)
            {
                _memberTargets.Clear();
                var drive = content.DriveTarget is not null
                    ? ReferenceMember(content.DriveTarget)
                    : LinkValues.Reference(CompanionMember(CompanionOf(content.DrivesCompanion!.NodeId, content.DrivesCompanion.Port),
                        layout.Graph.Nodes.Single(other => other.Id == content.DrivesCompanion.NodeId), content.DrivesCompanion.Port));
                var proxyId = nodeIdentity.ProxyId ?? slotId + "_drive";
                var proxyMembers = new JsonObject { ["Node"] = LinkValues.Reference(componentId) };
                if (_memberTargets.Count > 0)
                    _deferred.Add(new DeferredMember(proxyId, "Drive", drive, [.. _memberTargets]));
                else
                    proxyMembers["Drive"] = drive;
                if (nodeIdentity.Exists)
                    _existingWrites.Add(new ExistingWrite(proxyId, proxyMembers));
                else
                {
                    _operations.Add(new JsonObject
                    {
                        ["$type"] = "addComponent",
                        ["containerSlotId"] = slotId,
                        ["data"] = new JsonObject { ["id"] = proxyId, ["componentType"] = EncodeProxy(node.Type), ["members"] = proxyMembers },
                    });
                }
            }
        }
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
        if (_memberTargets.Count > 0)
            _deferred.Add(new DeferredMember(companionId, held, value, [.. _memberTargets]));
        else
            members[held] = value;
        if (exists)
        {
            _existingWrites.Add(new ExistingWrite(companionId, members));
            return;
        }

        _operations.Add(new JsonObject
        {
            ["$type"] = "addComponent",
            ["containerSlotId"] = slotId,
            ["data"] = new JsonObject { ["id"] = companionId, ["componentType"] = Encode(new BoundComponent(definition, [type])), ["members"] = members },
        });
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
