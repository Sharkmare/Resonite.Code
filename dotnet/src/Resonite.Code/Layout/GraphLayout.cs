namespace Resonite.Code.Layout;

/// <summary>How the sources read by several ports are laid out.</summary>
public enum InputSources
{
    /// <summary>A source read by several ports is copied per reader where a copy evaluates the same (SourceCopies), so
    /// no wire fans across the graph. The default, for readability.</summary>
    Split,

    /// <summary>One source feeds every reader and stands behind the plane beside the first of them: fewer nodes.</summary>
    Shared,
}

public sealed record LayoutOptions
{
    /// <summary>Metres of bands before a new block of columns starts: 0 never wraps, null picks a roughly square page.</summary>
    public double? WrapHeight { get; init; }

    /// <summary>Put a relay on every wire that would still pass through a node in the reading plane, where a relay fits.</summary>
    public bool Relays { get; init; } = true;

    public InputSources Inputs { get; init; } = InputSources.Split;

    /// <summary>Whether a copy of this node, which reads other nodes, computes the same value as the original: in the
    /// engine a value or object function node that is not a Random. Null copies only pure inputs.</summary>
    public Func<FluxNode, bool>? IsComputedNode { get; init; }
}

/// <summary>A relay the layout put on a wire, and the wire it carries.</summary>
public sealed record AddedRelay(string Id, string Type, string Source, string Target, string Port);

/// <summary>A wire that needed a relay and keeps its wire, with the reason.</summary>
public sealed record RelayNotFitting(string Source, string Target, string? Port, string Reason);

public sealed record LayoutResult(
    FluxGraph Graph,
    IReadOnlyDictionary<string, NodePosition> Positions,
    int Blocks,
    IReadOnlyDictionary<string, int> SourceCopies,
    IReadOnlyList<AddedRelay> RelaysAdded,
    IReadOnlyList<RelayNotFitting> RelaysNotFitting,
    int Relays,
    int WiresThroughNodesInPlane,
    int WiresThroughNodesOffPlane,
    double Width,
    double Height)
{
    /// <summary>A person in the world reads the finished graph as a stack.</summary>
    public bool Tower => ColumnLayout.IsTower(Width, Height);
}

/// <summary>Lays a ProtoFlux graph out to be read: shared sources split
/// per reader (unless Inputs is Shared), the column layout, then a relay on every wire still passing through a node in
/// the reading plane (unless Relays is off), and the layout again with the relays in it.</summary>
public static class GraphLayout
{
    private static readonly HashSet<string> RelayFamilies = new(StringComparer.Ordinal)
    {
        "ValueRelay", "ObjectRelay", "CallRelay", "AsyncCallRelay", "ContinuationRelay",
    };

    private const string RelayInputPort = "Input";
    private const string ListElementReason = "the wire is an element of a list port, which keeps its wire";
    private const string NoDataRelayReason = "no relay carries this input's type";
    private const string NoImpulseRelayReason = "no relay fits this impulse's kind and target";

    public static LayoutResult LayOut(FluxGraph graph, LayoutOptions? options = null)
    {
        options ??= new LayoutOptions();
        var (working, copies) = options.Inputs == InputSources.Split
            ? SourceCopies.Split(graph, options.IsComputedNode)
            : (graph.Clone(), new Dictionary<string, int>(StringComparer.Ordinal));
        var layoutGraph = ToLayoutGraph(working);
        var (positions, blocks) = ColumnLayout.LayOut(layoutGraph, options.WrapHeight);
        var added = new List<AddedRelay>();
        var refused = new List<RelayNotFitting>();
        if (options.Relays)
        {
            var crossing = ColumnLayout.HittingWires(ColumnLayout.DrawnWires(layoutGraph), positions, layoutGraph.SizeOf)
                .Where(hit => hit.InPlane && !layoutGraph.RelayEnds.ContainsKey(hit.Source) && !layoutGraph.RelayEnds.ContainsKey(hit.Target))
                .Select(hit => (hit.Source, hit.Target)).Distinct().ToList();
            foreach (var (source, target) in crossing)
            {
                int refusedBefore = refused.Count;
                int addedBefore = added.Count;
                InsertRelays(working, source, target, added, refused);
                if (added.Count == addedBefore && refused.Count == refusedBefore)
                    refused.Add(new RelayNotFitting(source, target, null, ListElementReason));
            }
            if (added.Count > 0)
            {
                layoutGraph = ToLayoutGraph(working);
                (positions, blocks) = ColumnLayout.LayOut(layoutGraph, options.WrapHeight);
            }
        }
        var left = ColumnLayout.HittingWires(ColumnLayout.DrawnWires(layoutGraph), positions, layoutGraph.SizeOf);
        var (width, height) = ColumnLayout.Extent(positions, layoutGraph.SizeOf);
        return new LayoutResult(working, positions, blocks, copies, added, refused, layoutGraph.RelayEnds.Count,
            left.Count(hit => hit.InPlane), left.Count(hit => !hit.InPlane), width, height);
    }

    /// <summary>The graph indexed for the columns. A relay node with one wire in and one out of the same kind is taken for
    /// a relay on that wire: it is set on the wire, not in the columns, and the wire joins the nodes at its two ends.</summary>
    public static LayoutGraph ToLayoutGraph(FluxGraph graph)
    {
        var members = graph.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var dataIn = new Dictionary<string, List<DataWire>>(StringComparer.Ordinal);
        var dataOut = new Dictionary<string, List<DataWire>>(StringComparer.Ordinal);
        var impulsesIn = new Dictionary<string, List<ImpulseWire>>(StringComparer.Ordinal);
        var impulsesOut = new Dictionary<string, List<ImpulseWire>>(StringComparer.Ordinal);
        foreach (var wire in graph.Reads.Where(wire => members.Contains(wire.Source) && members.Contains(wire.Target)))
        {
            ListOf(dataIn, wire.Target).Add(wire);
            ListOf(dataOut, wire.Source).Add(wire);
        }
        foreach (var impulse in graph.Impulses.Where(impulse => members.Contains(impulse.Source) && members.Contains(impulse.Target)))
        {
            ListOf(impulsesIn, impulse.Target).Add(impulse);
            ListOf(impulsesOut, impulse.Source).Add(impulse);
        }
        int Count<T>(Dictionary<string, List<T>> map, string id) => map.TryGetValue(id, out var list) ? list.Count : 0;
        bool IsWireRelay(FluxNode node)
        {
            if (!RelayFamilies.Contains(FluxGraph.Family(node.Type)))
                return false;
            int dataIns = Count(dataIn, node.Id), dataOuts = Count(dataOut, node.Id);
            int impulseIns = Count(impulsesIn, node.Id), impulseOuts = Count(impulsesOut, node.Id);
            return (dataIns == 1 && dataOuts == 1 && impulseIns == 0 && impulseOuts == 0)
                   || (impulseIns == 1 && impulseOuts == 1 && dataIns == 0 && dataOuts == 0);
        }
        var relays = graph.Nodes.Where(IsWireRelay).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        string Upstream(string id)
        {
            for (int hops = 0; relays.Contains(id) && hops < graph.Nodes.Count; hops++)
                id = dataIn.TryGetValue(id, out var ins) ? ins[0].Source : impulsesIn[id][0].Source;
            return id;
        }
        string Downstream(string id)
        {
            for (int hops = 0; relays.Contains(id) && hops < graph.Nodes.Count; hops++)
                id = dataOut.TryGetValue(id, out var outs) ? outs[0].Target : impulsesOut[id][0].Target;
            return id;
        }

        var layoutGraph = new LayoutGraph();
        foreach (var node in graph.Nodes)
        {
            if (relays.Contains(node.Id))
                layoutGraph.AddRelay(node.Id, node.Panel, Upstream(node.Id), Downstream(node.Id));
            else
                layoutGraph.AddNode(node.Id, node.Panel);
        }
        foreach (var node in graph.Nodes)
        {
            if (relays.Contains(node.Id))
                continue;
            // the engine lists a node's fixed inputs, then its references, then its input lists
            foreach (var wire in (dataIn.GetValueOrDefault(node.Id) ?? []).OrderBy(wire => (int)wire.Shape))
                layoutGraph.AddRead(node.Id, Upstream(wire.Source));
            foreach (var impulse in (impulsesOut.GetValueOrDefault(node.Id) ?? []).OrderBy(impulse => impulse.ListElement ? 1 : 0))
                layoutGraph.AddFire(node.Id, Downstream(impulse.Target));
        }
        return layoutGraph;
    }

    /// <summary>A relay on every fixed-port wire from source into target whose relay type is certain; the rest are refused.</summary>
    private static void InsertRelays(FluxGraph graph, string source, string target, List<AddedRelay> added, List<RelayNotFitting> refused)
    {
        for (int index = 0; index < graph.Reads.Count; index++)
        {
            var wire = graph.Reads[index];
            if (wire.Target != target || wire.Source != source || wire.Shape != InputShape.Input)
                continue;
            string? relayType = wire.Kind switch
            {
                InputKind.Value when wire.ValueType is not null => $"ValueRelay<{wire.ValueType}>",
                InputKind.Object when wire.ValueType is not null => $"ObjectRelay<{wire.ValueType}>",
                _ => null,
            };
            if (relayType is null)
            {
                refused.Add(new RelayNotFitting(source, target, wire.TargetPort, NoDataRelayReason));
                continue;
            }
            string relay = NewRelayId(graph, target);
            graph.Nodes.Add(new FluxNode(relay, relayType, NodePanel.Relay));
            graph.Reads[index] = wire with { Source = relay, SourceOutput = null };
            graph.Reads.Add(wire with { Target = relay, TargetPort = RelayInputPort });
            added.Add(new AddedRelay(relay, relayType, source, target, wire.TargetPort));
        }
        for (int index = 0; index < graph.Impulses.Count; index++)
        {
            var impulse = graph.Impulses[index];
            if (impulse.Source != source || impulse.Target != target || impulse.ListElement)
                continue;
            (string Type, string Output)? fitting = impulse.Kind switch
            {
                ImpulseKind.Call => ("CallRelay", "OnTriggered"),
                ImpulseKind.AsyncCall => ("AsyncCallRelay", "OnTriggered"),
                ImpulseKind.Continuation when impulse.TargetIsSynchronous => ("ContinuationRelay", "Next"),
                _ => null,
            };
            if (fitting is null)
            {
                refused.Add(new RelayNotFitting(source, target, impulse.SourcePort, NoImpulseRelayReason));
                continue;
            }
            string relay = NewRelayId(graph, target);
            graph.Nodes.Add(new FluxNode(relay, fitting.Value.Type, NodePanel.Relay));
            // a ContinuationRelay is itself a synchronous operation; the relay's output keeps the impulse's kind
            graph.Impulses[index] = impulse with { Target = relay, TargetIsSynchronous = true };
            graph.Impulses.Add(impulse with { Source = relay, SourcePort = fitting.Value.Output });
            added.Add(new AddedRelay(relay, fitting.Value.Type, source, target, impulse.SourcePort));
        }
    }

    private static string NewRelayId(FluxGraph graph, string target)
    {
        var taken = graph.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        for (int number = 1; ; number++)
        {
            string id = $"{target} relay {number}";
            if (!taken.Contains(id))
                return id;
        }
    }

    private static List<T> ListOf<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        return list;
    }
}
