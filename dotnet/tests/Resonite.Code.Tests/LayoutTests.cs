using Resonite.Code.Layout;

namespace Resonite.Code.Tests;

public class LayoutTests
{
    private static readonly PanelSize Regular = NodePanel.Size(1, 1);

    private static FluxNode Node(string id, string type = "Function", PanelSize? panel = null) => new(id, type, panel ?? Regular);

    private static DataWire Read(string source, string target, string port = "A", InputKind kind = InputKind.Value, string? valueType = "float") =>
        new(source, null, target, port, kind, valueType);

    private static ImpulseWire Fire(string source, string target, ImpulseKind kind = ImpulseKind.Call, string port = "Next") =>
        new(source, port, target, kind, TargetIsSynchronous: true);

    private static FluxGraph Graph(IEnumerable<FluxNode> nodes, IEnumerable<DataWire>? reads = null, IEnumerable<ImpulseWire>? impulses = null)
    {
        var graph = new FluxGraph();
        graph.Nodes.AddRange(nodes);
        graph.Reads.AddRange(reads ?? []);
        graph.Impulses.AddRange(impulses ?? []);
        return graph;
    }

    private static readonly LayoutOptions Strip = new() { WrapHeight = 0 };

    [Fact]
    public void A_fired_node_stands_one_column_right_and_the_next_band_down()
    {
        var graph = Graph([Node("Trigger", "Action"), Node("Write", "Action")], impulses: [Fire("Trigger", "Write")]);
        var positions = GraphLayout.LayOut(graph, Strip).Positions;
        // a position is the panel's centre, and column 0 starts at x = 0
        Assert.Equal(Regular.Width / 2, positions["Trigger"].X, 4);
        Assert.Equal(positions["Trigger"].X + Regular.Width + ColumnLayout.ColumnGap, positions["Write"].X, 4);
        Assert.True(positions["Write"].Y < positions["Trigger"].Y);
    }

    [Fact]
    public void Inputs_stack_one_column_left_in_port_order()
    {
        var graph = Graph([Node("Add"), Node("First", "ValueInput<float>"), Node("Second", "ValueInput<float>")],
            [Read("First", "Add", "A"), Read("Second", "Add", "B")]);
        var positions = GraphLayout.LayOut(graph, Strip).Positions;
        Assert.Equal(positions["First"].X, positions["Second"].X);
        Assert.Equal(positions["Add"].X - Regular.Width - ColumnLayout.ColumnGap, positions["First"].X, 4);
        Assert.Equal(positions["Add"].Y, positions["First"].Y);
        Assert.True(positions["Second"].Y < positions["First"].Y);
        Assert.All(positions.Values, position => Assert.Equal(0, position.Z));
    }

    private static FluxGraph ConstantReadThreeTimes() =>
        Graph([Node("Constant", "ValueInput<float>"), Node("A"), Node("B"), Node("C")],
            [Read("Constant", "A"), Read("Constant", "B"), Read("Constant", "C")]);

    [Fact]
    public void Split_inputs_give_each_reader_its_own_copy_of_a_constant()
    {
        var result = GraphLayout.LayOut(ConstantReadThreeTimes(), Strip);
        Assert.Equal(2, result.SourceCopies["Constant"]);
        Assert.Equal(["Constant", "Constant copy 1", "Constant copy 2", "A", "B", "C"], result.Graph.Nodes.Select(node => node.Id));
        Assert.Equal(["Constant", "Constant copy 1", "Constant copy 2"], result.Graph.Reads.Select(wire => wire.Source));
        Assert.All(result.Graph.Nodes.Where(node => node.Id.StartsWith("Constant copy", StringComparison.Ordinal)),
            copy => Assert.Equal("Constant", copy.Name));
        Assert.All(result.Positions.Values, position => Assert.Equal(0, position.Z));
    }

    [Fact]
    public void Shared_inputs_keep_one_source_behind_the_plane_beside_its_first_reader()
    {
        var result = GraphLayout.LayOut(ConstantReadThreeTimes(), Strip with { Inputs = InputSources.Shared });
        Assert.Empty(result.SourceCopies);
        Assert.Equal(4, result.Graph.Nodes.Count);
        Assert.Equal(ColumnLayout.BehindPlane, result.Positions["Constant"].Z);
        Assert.Equal(result.Positions["A"].Y, result.Positions["Constant"].Y);
    }

    [Fact]
    public void A_node_in_a_chain_a_driven_node_and_a_node_that_reads_are_never_copied()
    {
        var graph = Graph(
            [Node("Fired", "ValueInput<float>"), Node("Driven", "ValueInput<float>"), Node("Reading", "ValueAdd<float>"), Node("Leaf", "ValueInput<float>"),
             Node("A"), Node("B"), Node("C"), Node("D"), Node("E"), Node("F"), Node("Go", "Action")],
            [Read("Fired", "A"), Read("Fired", "B"), Read("Driven", "C"), Read("Driven", "D"), Read("Leaf", "Reading"), Read("Reading", "E"), Read("Reading", "F")],
            [Fire("Go", "Fired")]);
        graph.Driven.Add("Driven");
        var (split, copies) = SourceCopies.Split(graph);
        Assert.Empty(copies);
        Assert.Equal(graph.Nodes.Count, split.Nodes.Count);
    }

    [Fact]
    public void A_computed_tree_the_caller_names_is_repeated_per_reader_down_to_its_leaves()
    {
        var graph = Graph([Node("Leaf", "ValueInput<float>"), Node("Sum", "ValueAdd<float>"), Node("A"), Node("B")],
            [Read("Leaf", "Sum"), Read("Sum", "A"), Read("Sum", "B")]);
        var (split, copies) = SourceCopies.Split(graph, node => node.Type.StartsWith("ValueAdd", StringComparison.Ordinal));
        Assert.Equal(1, copies["Sum"]);
        Assert.Equal(1, copies["Leaf"]);
        Assert.Contains(split.Reads, wire => wire.Source == "Leaf copy 1" && wire.Target == "Sum copy 1");
        Assert.Contains(split.Reads, wire => wire.Source == "Sum copy 1" && wire.Target == "B");
    }

    [Fact]
    public void A_copy_of_a_tree_reads_the_copy_its_original_was_given_earlier_in_the_same_pass()
    {
        // the user tree of a shrink graph: LocalUser read by a scale and by a root lookup three writers read
        var graph = Graph(
            [Node("Me", "LocalUser"), Node("Root", "UserRoot"), Node("Scale", "UserScale"), Node("Write A", "Write"), Node("Write B", "Write"), Node("Write C", "Write")],
            [Read("Me", "Scale", "User"), Read("Me", "Root", "User"), Read("Root", "Write A", "Root"), Read("Root", "Write B", "Root"),
             Read("Root", "Write C", "Root"), Read("Scale", "Write C", "Value")]);
        var (split, copies) = SourceCopies.Split(graph, node => node.Type is "LocalUser" or "UserRoot" or "UserScale");
        Assert.Equal(3, copies["Me"]);
        Assert.Equal(2, copies["Root"]);
        Assert.Equal(["Me", "Me copy 1", "Me copy 2", "Me copy 3", "Root", "Root copy 1", "Root copy 2", "Scale", "Write A", "Write B", "Write C"],
            split.Nodes.Select(node => node.Id));
        Assert.Equal(["Me", "Me copy 1", "Me copy 2", "Me copy 3"],
            split.Reads.Where(wire => wire.TargetPort == "User").OrderBy(wire => wire.Target, StringComparer.Ordinal).Select(wire => wire.Source).Order(StringComparer.Ordinal));
        Assert.Equal(4, split.Reads.Where(wire => wire.TargetPort == "User").Select(wire => wire.Source).Distinct().Count());
    }

    [Fact]
    public void A_value_read_far_from_its_action_comes_in_front_and_a_fan_of_them_sends_the_action_behind()
    {
        // Start fires Compute, which a display far below reads; Other reads it too in the second graph
        var oneReader = Graph([Node("Start", "Action"), Node("Compute", "Action"), Node("Later", "Action"), Node("Display")],
            [Read("Compute", "Display")], [Fire("Start", "Compute"), Fire("Start", "Later")]);
        var single = GraphLayout.LayOut(oneReader, Strip with { Relays = false }).Positions;
        Assert.Equal(ColumnLayout.FrontOfPlane, single["Display"].Z);

        var twoReaders = Graph([Node("Start", "Action"), Node("Compute", "Action"), Node("Later", "Action"), Node("Display"), Node("Other")],
            [Read("Compute", "Display"), Read("Compute", "Other")], [Fire("Start", "Compute"), Fire("Start", "Later")]);
        var fanned = GraphLayout.LayOut(twoReaders, Strip with { Relays = false, Inputs = InputSources.Shared }).Positions;
        Assert.Equal(ColumnLayout.BehindPlane, fanned["Compute"].Z);
        Assert.Equal(0, fanned["Display"].Z);
        Assert.Equal(0, fanned["Other"].Z);
    }

    private static FluxGraph Dispatch(int handlers)
    {
        var nodes = new List<FluxNode> { Node("Hub", "Action") };
        var impulses = new List<ImpulseWire>();
        for (int index = 0; index < handlers; index++)
        {
            nodes.Add(Node($"Handler {index}", "Action", NodePanel.Size(4, 4)));
            impulses.Add(Fire("Hub", $"Handler {index}", port: $"Case {index}"));
        }
        return Graph(nodes, impulses: impulses);
    }

    [Fact]
    public void A_one_statement_dispatch_is_a_tower_as_a_strip_and_a_page_when_wrapped()
    {
        var strip = GraphLayout.LayOut(Dispatch(60), Strip with { Relays = false });
        Assert.Equal(1, strip.Blocks);
        Assert.True(strip.Tower, $"strip {strip.Width} x {strip.Height}");

        var page = GraphLayout.LayOut(Dispatch(60), new LayoutOptions { Relays = false });
        Assert.True(page.Blocks > 1);
        Assert.False(page.Tower, $"page {page.Width} x {page.Height}");
        Assert.True(page.Height < page.Width * 2, $"page {page.Width} x {page.Height}");
        AssertNoPanelsOverlapInThePlane(page);
    }

    [Fact]
    public void A_trigger_with_a_tall_input_stack_wraps_into_a_page_that_is_not_taller_than_wide()
    {
        // one action reading 30 sums of two constants: the automatic page leaves it tall, so smaller pages are tried
        var nodes = new List<FluxNode> { Node("Trigger", "Action"), Node("Write", "Action", NodePanel.Size(30, 1)) };
        var reads = new List<DataWire>();
        for (int index = 0; index < 30; index++)
        {
            nodes.AddRange([Node($"Sum {index}"), Node($"Left {index}", "ValueInput<float>"), Node($"Right {index}", "ValueInput<float>")]);
            reads.AddRange([Read($"Sum {index}", "Write", $"Input {index}"), Read($"Left {index}", $"Sum {index}", "A"), Read($"Right {index}", $"Sum {index}", "B")]);
        }
        var graph = Graph(nodes, reads, [Fire("Trigger", "Write")]);
        var strip = GraphLayout.LayOut(graph, Strip with { Relays = false });
        Assert.True(strip.Height > strip.Width * 3, $"strip {strip.Width} x {strip.Height}");
        var page = GraphLayout.LayOut(graph, new LayoutOptions { Relays = false });
        Assert.True(page.Height < page.Width * 1.5, $"page {page.Width} x {page.Height}");
        AssertNoPanelsOverlapInThePlane(page);
    }

    private static FluxGraph Chain(int length)
    {
        var nodes = new List<FluxNode>();
        var reads = new List<DataWire>();
        for (int link = 0; link < length; link++)
        {
            nodes.Add(Node($"Link {link}", link == 0 ? "ValueInput<float>" : "Step"));
            if (link > 0)
                reads.Add(Read($"Link {link - 1}", $"Link {link}"));
        }
        nodes.AddRange([Node("Reader A"), Node("Reader B")]);
        reads.AddRange([Read($"Link {length - 1}", "Reader A"), Read($"Link {length - 1}", "Reader B")]);
        return Graph(nodes, reads);
    }

    [Fact]
    public void A_computed_tree_is_copied_up_to_eight_nodes_and_fans_out_past_that()
    {
        static bool Step(FluxNode node) => node.Type == "Step";
        Assert.Equal(1, SourceCopies.Split(Chain(8), Step).Copies["Link 7"]);
        Assert.Empty(SourceCopies.Split(Chain(9), Step).Copies);
    }

    [Fact]
    public void Fixed_inputs_stack_above_references_and_list_elements_whatever_order_they_are_given_in()
    {
        var graph = Graph([Node("Reader"), Node("Element", "ValueInput<float>"), Node("Reference", "RefObjectInput<Slot>"), Node("Input", "ValueInput<float>")],
            [Read("Element", "Reader", "Items") with { Shape = InputShape.ListElement }, Read("Reference", "Reader", "Target") with { Shape = InputShape.Reference },
             Read("Input", "Reader", "Value")]);
        Assert.Equal(["Input", "Reference", "Element"], GraphLayout.ToLayoutGraph(graph).SourcesOf("Reader"));
        var positions = GraphLayout.LayOut(graph, Strip).Positions;
        Assert.True(positions["Input"].Y > positions["Reference"].Y && positions["Reference"].Y > positions["Element"].Y);
    }

    private static void AssertNoPanelsOverlapInThePlane(LayoutResult result)
    {
        var sizes = result.Graph.Nodes.ToDictionary(node => node.Id, node => node.Panel);
        var boxes = result.Positions.Where(entry => entry.Value.Z == 0).Select(entry => (entry.Key, Box: ColumnLayout.BoxOf(entry.Value, sizes[entry.Key]))).ToList();
        for (int first = 0; first < boxes.Count; first++)
            for (int second = first + 1; second < boxes.Count; second++)
            {
                var (a, b) = (boxes[first].Box, boxes[second].Box);
                bool overlap = a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;
                Assert.False(overlap, $"{boxes[first].Key} overlaps {boxes[second].Key}");
            }
    }

    // Hub fires a wide action and then a narrow one below it, in the same column: the narrow one's left edge is recessed,
    // so the wire from Hub to it runs through the wide action, and both ends and the node in the way are actions.
    private static FluxGraph WireThroughAnAction(ImpulseKind kind)
    {
        var wide = NodePanel.Size(300, true, 1, 1, 0);
        var narrow = NodePanel.Size(64, true, 1, 1, 0);
        return Graph([Node("Hub", "Action"), Node("Wide", "Action", wide), Node("Narrow", "Action", narrow)],
            impulses: [Fire("Hub", "Wide", port: "First"), Fire("Hub", "Narrow", kind, "Second")]);
    }

    [Fact]
    public void A_wire_through_an_action_gets_a_relay_in_front_halfway_along_it()
    {
        var withoutRelays = GraphLayout.LayOut(WireThroughAnAction(ImpulseKind.Call), Strip with { Relays = false });
        Assert.Equal(1, withoutRelays.WiresThroughNodesInPlane);

        var result = GraphLayout.LayOut(WireThroughAnAction(ImpulseKind.Call), Strip);
        var relay = Assert.Single(result.RelaysAdded);
        Assert.Equal("CallRelay", relay.Type);
        Assert.Equal(("Hub", "Narrow", "Second"), (relay.Source, relay.Target, relay.Port));
        Assert.Equal(0, result.WiresThroughNodesInPlane);
        Assert.Equal(1, result.Relays);
        var at = result.Positions[relay.Id];
        Assert.Equal(ColumnLayout.FrontOfPlane, at.Z);
        Assert.InRange(at.Y, result.Positions["Narrow"].Y, result.Positions["Hub"].Y);
        Assert.Contains(result.Graph.Impulses, impulse => impulse.Source == "Hub" && impulse.Target == relay.Id && impulse.SourcePort == "Second");
        Assert.Contains(result.Graph.Impulses, impulse => impulse.Source == relay.Id && impulse.Target == "Narrow" && impulse.SourcePort == "OnTriggered");
    }

    [Fact]
    public void A_wire_no_relay_fits_keeps_its_wire_and_is_listed()
    {
        var result = GraphLayout.LayOut(WireThroughAnAction(ImpulseKind.Other), Strip);
        Assert.Empty(result.RelaysAdded);
        var refusal = Assert.Single(result.RelaysNotFitting);
        Assert.Equal(("Hub", "Narrow", "Second"), (refusal.Source, refusal.Target, refusal.Port));
        Assert.Equal(1, result.WiresThroughNodesInPlane);
    }

    [Fact]
    public void A_value_an_action_reads_from_an_action_gets_a_value_relay_of_its_type()
    {
        var graph = WireThroughAnAction(ImpulseKind.Call);
        graph.Impulses.RemoveAll(impulse => impulse.Target == "Narrow");
        graph.Impulses.Add(Fire("Wide", "Narrow"));
        // Narrow reads Hub's value: its wire crosses Wide, which stands between them in Narrow's column
        graph.Reads.Add(Read("Hub", "Narrow", "Value", InputKind.Value, "float3"));
        var result = GraphLayout.LayOut(graph, Strip);
        var relay = Assert.Single(result.RelaysAdded, added => added.Port == "Value");
        Assert.Equal("ValueRelay<float3>", relay.Type);
        Assert.Contains(result.Graph.Reads, wire => wire.Source == "Hub" && wire.Target == relay.Id && wire.TargetPort == "Input");
        Assert.Contains(result.Graph.Reads, wire => wire.Source == relay.Id && wire.Target == "Narrow" && wire.TargetPort == "Value");
    }

    [Fact]
    public void A_relay_already_on_a_wire_is_set_on_the_wire_and_not_in_the_columns()
    {
        var graph = Graph([Node("Source", "ValueInput<float>"), Node("Relay", "ValueRelay<float>", NodePanel.Relay), Node("Reader")],
            [Read("Source", "Relay", "Input"), Read("Relay", "Reader")]);
        var layoutGraph = GraphLayout.ToLayoutGraph(graph);
        Assert.Equal(("Source", "Reader"), layoutGraph.RelayEnds["Relay"]);
        Assert.DoesNotContain("Relay", layoutGraph.Order);
        var positions = GraphLayout.LayOut(graph, Strip).Positions;
        Assert.Equal(ColumnLayout.FrontOfPlane, positions["Relay"].Z);
        Assert.InRange(positions["Relay"].X, positions["Source"].X, positions["Reader"].X);
    }

    [Fact]
    public void A_panel_is_sized_as_the_engine_draws_it()
    {
        // ProtoFluxNodeVisual: 24 header + 16 footer + 3 rows of 32, 128 units wide, 0.0009375 m a unit
        var panel = NodePanel.Size(3, 2);
        Assert.Equal(128 * NodePanel.UnitMetres, panel.Width, 9);
        Assert.Equal((24 + 16 + 3 * 32) * NodePanel.UnitMetres, panel.Height, 9);
        Assert.Equal(new PanelSize(32 * NodePanel.UnitMetres, 32 * NodePanel.UnitMetres), NodePanel.Relay);
        // a colour ValueInput draws four fields of 32, 2 apart
        Assert.Equal(4 * 32 + 3 * 2, NodePanel.ContentUnits(4));
    }
}
