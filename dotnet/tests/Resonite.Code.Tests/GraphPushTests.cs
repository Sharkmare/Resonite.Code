using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Link;

namespace Resonite.Code.Tests;

// A graph is pushed in the shape Slot.SaveObject writes for one the editor built: a node component per slot, ports as
// members holding the node or output member read, global ports through a companion beside the node, a drive's target
// on its proxy. The fake host answers getComponent with every port of a node, as the engine does.
public sealed class GraphPushTests
{
    private static readonly string DoorPath = Path.Combine(RepositoryPaths.Root, "examples", "sliding_door.rcode");

    private sealed record Pushed(JsonObject Tree, Dictionary<string, JsonObject> Components, Dictionary<string, string> MemberOwners);

    private static async Task<Pushed> PushDoor()
    {
        var catalog = Catalog.Load(RepositoryPaths.TestCatalogPath);
        var result = Checker.Check(File.ReadAllText(DoorPath), catalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        using var host = new FakeLinkHost(catalog);
        using var client = await LinkClient.Connect(host.Port, CancellationToken.None);
        var plan = ObjectPush.Build(Assert.Single(result.Objects), catalog, "Root", "RCode_door", result);
        Assert.Empty(plan.SkippedGraphs);
        var pushed = await client.Push(plan);
        var tree = await client.ReadSlotJson(pushed.RootId);

        var components = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        void Walk(JsonObject slot)
        {
            foreach (var component in slot["components"]!.AsArray().Select(node => node!.AsObject()))
            {
                var id = component["id"]!.GetValue<string>();
                components[id] = component;
                foreach (var (_, member) in component["members"]!.AsObject())
                    if (member?["id"]?.GetValue<string>() is { } memberId)
                        owners[memberId] = id;
            }

            foreach (var child in slot["children"]!.AsArray())
                Walk(child!.AsObject());
        }

        Walk(tree);
        return new Pushed(tree, components, owners);
    }

    private static JsonObject OfType(Pushed pushed, string encodedPrefix) =>
        Assert.Single(pushed.Components.Values, component => component["componentType"]!.GetValue<string>().StartsWith(encodedPrefix, StringComparison.Ordinal));

    private static string Target(JsonObject component, string member) => component["members"]![member]!["targetId"]!.GetValue<string>();

    [Fact]
    public async Task TheDoorGraphLandsAsTheEngineSavesIt()
    {
        var pushed = await PushDoor();
        const string Nodes = "[ProtoFluxBindings]FrooxEngine.ProtoFlux.Runtimes.Execution.Nodes.";

        var events = OfType(pushed, Nodes + "FrooxEngine.Interaction.ButtonEvents");
        var write = OfType(pushed, Nodes + "FrooxEngine.Variables.WriteDynamicValueVariable<bool>");
        var not = OfType(pushed, Nodes + "Operators.NOT_Bool");
        var drive = OfType(pushed, "[ProtoFluxBindings]FrooxEngine.FrooxEngine.ProtoFlux.CoreNodes.ValueFieldDrive<float3>");

        // an impulse output holds the node it fires; a port reading a node whole holds the node
        Assert.Equal(write["id"]!.GetValue<string>(), Target(events, "Pressed"));
        Assert.Equal(not["id"]!.GetValue<string>(), Target(write, "Value"));

        // a named output is its own member: the read holds that member's ID, written in the second batch
        var notInput = Target(not, "A");
        var read = pushed.Components[pushed.MemberOwners[notInput]];
        Assert.StartsWith(Nodes + "FrooxEngine.Variables.DynamicVariableValueInput<bool>", read["componentType"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(read["members"]!["Value"]!["id"]!.GetValue<string>(), notInput);

        // a global port holds a companion on the node's own slot, which holds the element
        var button = pushed.Components[Target(events, "Button")];
        Assert.Equal("[FrooxEngine]FrooxEngine.ProtoFlux.GlobalReference<[FrooxEngine]FrooxEngine.IButton>", button["componentType"]!.GetValue<string>());
        Assert.Equal("RCode_door_press", Target(button, "Reference"));
        var name = pushed.Components[Target(read, "VariableName")];
        Assert.Equal("[FrooxEngine]FrooxEngine.ProtoFlux.GlobalValue<string>", name["componentType"]!.GetValue<string>());
        Assert.Equal("Door/IsOpen", name["members"]!["Value"]!["value"]!.GetValue<string>());

        // the drive's target is on the proxy beside it, which names the drive node
        var proxy = OfType(pushed, "[FrooxEngine]FrooxEngine.ProtoFlux.CoreNodes.FieldDriveBase<float3>+Proxy");
        Assert.Equal(drive["id"]!.GetValue<string>(), Target(proxy, "Node"));
        Assert.Equal("RCode_door_panel.Position", Target(proxy, "Drive"));
    }

    [Fact]
    public async Task EveryNodeHasItsOwnSlotUnderTheGraph()
    {
        var pushed = await PushDoor();
        JsonObject? graph = null;
        void Find(JsonObject slot)
        {
            if (slot["name"]!["value"]!.GetValue<string>() == "Door Logic")
                graph = slot;
            foreach (var child in slot["children"]!.AsArray())
                Find(child!.AsObject());
        }

        Find(pushed.Tree);
        Assert.NotNull(graph);
        var nodeSlots = graph!["children"]!.AsArray().Select(child => child!.AsObject()).ToList();
        Assert.All(nodeSlots, slot => Assert.Single(slot["components"]!.AsArray(),
            component => component!["componentType"]!.GetValue<string>().StartsWith("[ProtoFluxBindings]", StringComparison.Ordinal)));
        var positions = nodeSlots.Select(slot => slot["position"]!["value"]!.ToJsonString()).ToList();
        Assert.Equal(positions.Count, positions.Distinct().Count());
    }
}
