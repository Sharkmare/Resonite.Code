using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Lowering;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

/// <summary>Pushes a laid out graph in the shape Slot.SaveObject writes for one the editor built (Resonite.Objects ProtoFluxShapeProbe): a node component per slot, ports as members, global ports through a companion, a drive's target on its proxy.</summary>
public sealed partial class ObjectPush
{
    private const string FieldDriveProxy = "FieldDriveBase.Proxy";
    private const string ReferenceDriveProxy = "ReferenceDrive.Proxy";
    private const string GlobalReferenceType = "GlobalReference";
    private const string GlobalValueType = "GlobalValue";
    private const string HeldReference = "Reference";
    private const string HeldValue = "Value";

    private readonly Dictionary<GraphDeclaration, LayoutResult> _laidOut = [];
    private int _graphs;

    private void LayOutGraphs(ObjectSlot slot, CheckResult checkResult)
    {
        foreach (var graph in slot.Graphs)
        {
            var layout = GraphLayout.LayOut(GraphLowering.Lower(graph, checkResult, _catalog, _model));
            _laidOut[graph] = layout;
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

    private void AddGraph(GraphDeclaration graph, LayoutResult layout, string parentSlotId)
    {
        var graphSlot = graph.Id is null ? $"{_prefix}__graph{++_graphs}" : LinkId(graph.Id);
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

        var nodeSlots = layout.Graph.Nodes.ToDictionary(node => node.Id, node => $"{graphSlot}_{node.Id}", StringComparer.Ordinal);
        var pushedNodes = new List<PushedNode>();
        _pushedGraphs.Add(new PushedGraph(graph.Name, graphSlot, pushedNodes));
        string NodeComponent(string nodeId) => nodeSlots[nodeId] + "_node";
        string CompanionOf(string nodeId, string port) => $"{nodeSlots[nodeId]}_{port}";

        foreach (var node in layout.Graph.Nodes)
        {
            var slotId = nodeSlots[node.Id];
            var position = layout.Positions[node.Id];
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
                        ["value"] = new JsonObject { ["x"] = position.X, ["y"] = position.Y, ["z"] = position.Z },
                    },
                },
            });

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
                        AddCompanion(CompanionOf(node.Id, port), slotId, global);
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

            _operations.Add(new JsonObject
            {
                ["$type"] = "addComponent",
                ["containerSlotId"] = slotId,
                ["data"] = new JsonObject { ["id"] = componentId, ["componentType"] = EncodeNode(node.Type), ["members"] = members },
            });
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
                var proxyId = slotId + "_drive";
                var proxyMembers = new JsonObject { ["Node"] = LinkValues.Reference(componentId) };
                if (_memberTargets.Count > 0)
                    _deferred.Add(new DeferredMember(proxyId, "Drive", drive, [.. _memberTargets]));
                else
                    proxyMembers["Drive"] = drive;
                _operations.Add(new JsonObject
                {
                    ["$type"] = "addComponent",
                    ["containerSlotId"] = slotId,
                    ["data"] = new JsonObject { ["id"] = proxyId, ["componentType"] = EncodeProxy(node.Type), ["members"] = proxyMembers },
                });
            }
        }
    }

    /// <summary>An output or operation member has an ID only once its component exists, so it is read back and written in the second batch</summary>
    private JsonObject PortReference(string componentId, string? member)
    {
        if (member is null)
            return LinkValues.Reference(componentId);
        var placeholder = MemberId(componentId, member);
        _memberTargets.Add(new MemberTarget(placeholder, componentId, member));
        return LinkValues.Reference(placeholder);
    }

    private void AddCompanion(string companionId, string slotId, GlobalNodeValue global)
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
