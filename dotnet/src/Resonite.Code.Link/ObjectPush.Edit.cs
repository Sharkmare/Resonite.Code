using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Lowering;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

/// <summary>What an edit does: components to add, members to rewrite, slots to remove.</summary>
public sealed record EditPlan(
    JsonArray Additions,
    IReadOnlyList<ExistingWrite> Writes,
    IReadOnlyList<DeferredMember> Deferred,
    IReadOnlyList<string> RemovedSlotIds,
    IReadOnlyDictionary<string, JsonObject> LiveMembers,
    IReadOnlyDictionary<string, string> KnownMemberIds,
    int NodesKept,
    int NodesAdded,
    int NodesRemoved);

public sealed partial class ObjectPush
{
    private const string GrowingArrayReason = "SyncArray.SetFrom writes the element at Count through this[Count] where it should append (it tests Count < index), "
        + "so a longer write throws in the engine";

    private ReadResult _read = null!;
    private string _editTag = "";
    private readonly List<string> _removedSlotIds = [];
    private int _nodesKept;
    private int _nodesAdded;

    /// <summary>Plans the writes that make the session match the text, keeping every ID the text leaves alone.</summary>
    public static EditPlan BuildEdit(ObjectModel model, CheckResult checkResult, Catalog catalog, ReadResult read, JsonObject liveRoot, string editTag)
    {
        foreach (var graph in read.Graphs.Where(graph => graph.Problems.Count > 0))
            throw new LinkException($"graph {graph.Name} cannot be read back as text, so it cannot be edited: {string.Join("; ", graph.Problems)}");

        var push = new ObjectPush(catalog, model, "edit") { _idOverrides = read.LinkIdByTextId, _read = read, _editTag = editTag };
        push.NameElements(model.Root);
        push.LayOutGraphs(model.Root, checkResult);
        push.EditSlot(model.Root, liveRoot);

        var liveMembers = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        CollectLiveMembers(liveRoot, liveMembers);
        return new EditPlan(push._operations, push._existingWrites, push._deferred, push._removedSlotIds, liveMembers, read.MemberIdByPlaceholder,
            push._nodesKept, push._nodesAdded, push._removedSlotIds.Count);
    }

    private static void CollectLiveMembers(JsonObject slot, Dictionary<string, JsonObject> liveMembers)
    {
        foreach (var component in (slot["components"] as JsonArray ?? []).OfType<JsonObject>())
            liveMembers[component["id"]!.GetValue<string>()] = component["members"] as JsonObject ?? [];
        foreach (var child in (slot["children"] as JsonArray ?? []).OfType<JsonObject>())
            CollectLiveMembers(child, liveMembers);
    }

    private static string IdOf(JsonObject element) => element["id"]!.GetValue<string>();

    private static List<JsonObject> ChildrenOf(JsonObject slot, string key) => (slot[key] as JsonArray ?? []).OfType<JsonObject>().ToList();

    private static LinkException Refuse(string message) => new(message + "; an edit applies changes to graphs and to values already there");

    private void EditSlot(ObjectSlot wanted, JsonObject live)
    {
        var liveId = IdOf(live);
        _slotIds[wanted] = liveId;
        var liveName = live["name"]?["value"]?.GetValue<string>();
        if (liveName != wanted.Name)
            throw Refuse($"slot '{liveName}' is named '{wanted.Name}' in the text");
        foreach (var property in wanted.Properties.Where(property => !_drivenMembers.Contains((wanted, property.Name))))
        {
            var (key, type, _) = SlotFields[property.Name];
            var written = LinkValues.Field(ObjectPushTypes.Expand(property), type, _catalog);
            if (!LinkJson.Contains(written, live[key]))
                throw Refuse($"slot '{wanted.Name}' has a different {property.Name} in the text, which writes {written.ToJsonString()} where the session holds {live[key]?.ToJsonString()}");
        }

        var liveComponents = ChildrenOf(live, "components");
        if (liveComponents.Count != wanted.Components.Count)
            throw Refuse($"slot '{wanted.Name}' holds {liveComponents.Count} component(s) in the session and {wanted.Components.Count} in the text");
        for (var index = 0; index < liveComponents.Count; index++)
        {
            var component = wanted.Components[index];
            var binding = component.Binding ?? throw new LinkException($"{TypeText.Format(component.Type)} is not in the catalog");
            if (Encode(binding) != liveComponents[index]["componentType"]?.GetValue<string>())
                throw Refuse($"slot '{wanted.Name}' holds a different component at position {index + 1}");
            _componentIds[component] = IdOf(liveComponents[index]);
        }

        for (var index = 0; index < liveComponents.Count; index++)
            EditComponent(wanted.Components[index], liveComponents[index]);

        var liveGraphs = _read.Graphs.Where(graph => graph.ParentId == liveId).ToList();
        if (liveGraphs.Count != wanted.Graphs.Count)
            throw Refuse($"slot '{wanted.Name}' holds {liveGraphs.Count} graph(s) in the session and {wanted.Graphs.Count} in the text");
        for (var index = 0; index < liveGraphs.Count; index++)
            EditGraph(wanted.Graphs[index], liveGraphs[index]);

        var graphSlotIds = _read.Graphs.Select(graph => graph.SlotId).ToHashSet(StringComparer.Ordinal);
        var liveChildren = ChildrenOf(live, "children").Where(child => !graphSlotIds.Contains(IdOf(child))).ToList();
        if (liveChildren.Count != wanted.Children.Count)
            throw Refuse($"slot '{wanted.Name}' holds {liveChildren.Count} child slot(s) in the session and {wanted.Children.Count} in the text");
        for (var index = 0; index < liveChildren.Count; index++)
            _slotIds[wanted.Children[index]] = IdOf(liveChildren[index]);
        for (var index = 0; index < liveChildren.Count; index++)
            EditSlot(wanted.Children[index], liveChildren[index]);
    }

    private void EditComponent(ObjectComponent component, JsonObject live)
    {
        var id = IdOf(live);
        var liveMembers = live["members"] as JsonObject ?? [];
        var writes = new JsonObject();
        foreach (var member in component.Members.Where(member => !_drivenMembers.Contains((component, member.Member.Name))))
        {
            var definition = member.Member;
            if (definition.Kind == MemberKind.Array)
            {
                if (EditArray(definition, (ListExpression)member.Value, liveMembers[definition.Name]) is { } array)
                    writes[definition.Name] = array;
                continue;
            }

            _memberTargets.Clear();
            var written = Member(definition, member.Value);
            if (_memberTargets.Count > 0)
                _deferred.Add(new DeferredMember(id, definition.Name, written, [.. _memberTargets]));
            else if (!LinkJson.Contains(written, liveMembers[definition.Name]))
                writes[definition.Name] = written;
        }

        if (writes.Count > 0)
            _existingWrites.Add(new ExistingWrite(id, writes));
    }

    /// <summary>A longer array is refused since the engine's SetFrom cannot append, any other is written whole.</summary>
    private JsonObject? EditArray(CatalogMember definition, ListExpression wanted, JsonNode? live)
    {
        var liveCount = (live?["values"] as JsonArray)?.Count ?? 0;
        if (wanted.Items.Count > liveCount)
            throw Refuse($"{definition.Name} would grow from {liveCount} to {wanted.Items.Count} value(s), and {GrowingArrayReason}");
        if (!ValueShapes.IsValueTypeName(definition.Type!, _catalog))
            return null;
        var written = LinkValues.Array(definition.Type!, wanted.Items, _catalog);
        return LinkJson.Contains(written, live) ? null : written;
    }

    private void EditGraph(GraphDeclaration graph, LiveGraph live)
    {
        var layout = _laidOut[graph];
        var wantedShape = GraphShape.FromFlux(layout.Graph, _catalog);
        var mapping = GraphMatch.Match(wantedShape, live.Shape);
        var wantedNodes = wantedShape.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);
        var liveNodes = live.Shape.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);

        var kept = new Dictionary<string, LiveNode>(StringComparer.Ordinal);
        var removed = new HashSet<string>(mapping.UnmatchedLive, StringComparer.Ordinal);
        foreach (var (wantedKey, liveKey) in mapping.WantedToLive)
        {
            if (wantedNodes[wantedKey].Values.Keys.Order(StringComparer.Ordinal).SequenceEqual(liveNodes[liveKey].Values.Keys.Order(StringComparer.Ordinal))
                && (layout.Graph.Nodes.First(node => node.Id == wantedKey).Content is { } content
                    ? content.DriveTarget is not null || content.DrivesCompanion is not null
                    : false) == (live.Nodes[liveKey].ProxyId is not null))
                kept[wantedKey] = live.Nodes[liveKey];
            else
                removed.Add(liveKey);
        }

        var identities = new Dictionary<string, NodeIdentity>(StringComparer.Ordinal);
        foreach (var node in layout.Graph.Nodes)
        {
            if (kept.TryGetValue(node.Id, out var existing))
                identities[node.Id] = new NodeIdentity(existing.SlotId, existing.Key, existing.CompanionIds, existing.ProxyId, true);
            else
            {
                var slot = $"{live.SlotId}_{_editTag}_{node.Id}";
                identities[node.Id] = new NodeIdentity(slot, slot + "_node", new Dictionary<string, string>(), null, false);
            }
        }

        var offsets = kept.Select(pair => (Live: SlotPosition(pair.Value.Slot), Wanted: layout.Positions[pair.Key])).ToList();
        var offset = offsets.Count == 0
            ? default
            : (offsets.Average(pair => pair.Live.X - pair.Wanted.X), offsets.Average(pair => pair.Live.Y - pair.Wanted.Y), offsets.Average(pair => pair.Live.Z - pair.Wanted.Z));

        var firstWrite = _existingWrites.Count;
        var firstDeferred = _deferred.Count;
        AddGraph(graph, layout, live.ParentId, new GraphIdentity(live.SlotId, identities, offset));

        var written = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var write in _existingWrites.Skip(firstWrite))
            foreach (var (name, _) in write.Members)
                (written.TryGetValue(write.ComponentId, out var names) ? names : written[write.ComponentId] = new HashSet<string>(StringComparer.Ordinal)).Add(name);
        foreach (var deferred in _deferred.Skip(firstDeferred))
            (written.TryGetValue(deferred.ComponentId, out var names) ? names : written[deferred.ComponentId] = new HashSet<string>(StringComparer.Ordinal)).Add(deferred.MemberName);

        foreach (var node in kept.Values)
        {
            var definition = node.Definition;
            var wires = definition.Inputs.Keys.Concat(definition.References.Keys.Where(port => !definition.Globals.Contains(port))).Concat(definition.ImpulseOutputs);
            var stale = new JsonObject();
            foreach (var port in wires.Where(port => node.Main["members"]?[port]?["targetId"] is not null && !(written.GetValueOrDefault(node.Key)?.Contains(port) ?? false)))
                stale[port] = LinkValues.Reference(null);
            if (stale.Count > 0)
                _existingWrites.Add(new ExistingWrite(node.Key, stale));
        }

        foreach (var liveKey in removed)
            _removedSlotIds.Add(live.Nodes[liveKey].SlotId);
        _nodesKept += kept.Count;
        _nodesAdded += layout.Graph.Nodes.Count - kept.Count;
    }

    private static (double X, double Y, double Z) SlotPosition(JsonObject slot)
    {
        var value = slot["position"]?["value"];
        double Axis(string name) => value?[name] is { } part ? part.Deserialize<double>(LinkConnection.WireOptions) : 0;
        return (Axis("x"), Axis("y"), Axis("z"));
    }
}
