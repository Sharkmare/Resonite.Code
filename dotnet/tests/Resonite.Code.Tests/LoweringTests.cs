using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Lowering;
using Resonite.Code.Syntax;

namespace Resonite.Code.Tests;

/// <summary>Each construct lowers to catalog node families plus the companions and proxy Slot.SaveObject writes.</summary>
public sealed class LoweringTests
{
    private static readonly Catalog TestCatalog = Catalog.Load(RepositoryPaths.TestCatalogPath);

    private static FluxGraph LowerFirstGraph(string source)
    {
        var result = Checker.Check(source, TestCatalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        var owner = result.Objects.Single();
        var graph = owner.Elements.Values.OfType<GraphElement>().Select(element => element.Graph).FirstOrDefault()
            ?? AllSlots(owner.Root).SelectMany(slot => slot.Graphs).First();
        return GraphLowering.Lower(graph, result, TestCatalog, owner);
    }

    private static IEnumerable<ObjectSlot> AllSlots(ObjectSlot slot) => new[] { slot }.Concat(slot.Children.SelectMany(AllSlots));

    private static FluxNode Single(FluxGraph graph, string type) => Assert.Single(graph.Nodes, node => node.Type == type);

    private static FluxNode Source(FluxGraph graph, FluxNode target, string port)
    {
        var wire = Assert.Single(graph.Reads, read => read.Target == target.Id && read.TargetPort == port);
        return graph.Nodes.Single(node => node.Id == wire.Source);
    }

    [Fact]
    public void AGraphDrivesAndReadsAnElementOfAListOfFields()
    {
        var graph = LowerFirstGraph("""
            object Face {
              BoxMesh as shape
              SkinnedMeshRenderer as body { Mesh = @shape; BlendShapeWeights = [0, 0] }
              graph Mouth {
                drive @body.BlendShapeWeights[1] = @body.BlendShapeWeights[0]
              }
            }
            """);
        var drive = Assert.Single(graph.Nodes, node => node.Content?.DriveTarget is not null);
        Assert.Equal(["BlendShapeWeights"], drive.Content!.DriveTarget!.Members);
        Assert.Equal(1, drive.Content.DriveTarget.ListIndex);
        Assert.Contains(graph.Nodes, node => node.Content?.Members.Values.OfType<GlobalNodeValue>().Any(global => global.Reference?.ListIndex == 0) == true);
    }

    [Fact]
    public void TheSlidingDoorLowersToTheEngineNodes()
    {
        var graph = LowerFirstGraph(File.ReadAllText(Path.Combine(RepositoryPaths.Root, "examples", "sliding_door.rcode")));

        var events = Single(graph, "ButtonEvents");
        var button = Assert.IsType<GlobalNodeValue>(events.Content!.Members["Button"]);
        Assert.Equal("press", button.Reference!.Id);

        var write = Single(graph, "WriteDynamicValueVariable<bool>");
        var fired = Assert.Single(graph.Impulses);
        Assert.Equal((events.Id, "Pressed", write.Id, (string?)null), (fired.Source, fired.SourcePort, fired.Target, fired.TargetOperation));

        var path = Source(graph, write, "Path");
        Assert.Equal("ValueObjectInput<string>", path.Type);
        Assert.Equal("Door/IsOpen", ((LiteralExpression)((LiteralNodeValue)path.Content!.Members["Value"]).Value).Value);

        var not = Source(graph, write, "Value");
        Assert.Equal("NOT_Bool", not.Type);
        var read = Source(graph, not, "A");
        Assert.Equal("DynamicVariableValueInput<bool>", read.Type);
        Assert.Equal("Value", graph.Reads.Single(wire => wire.Target == not.Id).SourceOutput);
        var name = Assert.IsType<GlobalNodeValue>(read.Content!.Members["VariableName"]);
        Assert.Equal("Door/IsOpen", ((LiteralExpression)name.Value!).Value);

        var drive = Single(graph, "ValueFieldDrive<float3>");
        Assert.Contains(drive.Id, graph.Driven);
        Assert.Equal(["panel"], [drive.Content!.DriveTarget!.Id]);
        Assert.Equal(["Position"], drive.Content.DriveTarget.Members);
        var lerp = Source(graph, drive, "Value");
        Assert.Equal("ValueSmoothLerp<float3>", lerp.Type);
        Assert.Equal("ValueConditional<float3>", Source(graph, lerp, "Input").Type);
        Assert.Equal("ValueInput<float>", Source(graph, lerp, "Speed").Type);

        // the runner reaches no node here: ButtonEvents fires from the button, not by itself
        Assert.DoesNotContain(graph.Nodes, node => node.Type == "HostUser");
        Assert.DoesNotContain(graph.Nodes, node => node.Content?.DrivesCompanion is not null);
    }

    [Fact]
    public void TheRunnerIsWiredIntoInputsAndDrivenIntoGlobalPorts()
    {
        var graph = LowerFirstGraph("""
            object Ticker {
              var Ticker/Count: int = 0
              var Ticker/Armed: bool = false
              graph Logic {
                runs GetActiveUserSelf()
                when Update().OnUpdate {
                  $Ticker/Count := $Ticker/Count + 1
                }
                when FireOnTrue(Condition = $Ticker/Armed).OnChanged {
                  $Ticker/Count := 0
                }
              }
            }
            """);

        // OnlyForUser is an input: the runner node is wired straight into it
        var detector = Single(graph, "FireOnTrue");
        Assert.Equal("GetActiveUserSelf", Source(graph, detector, "OnlyForUser").Type);

        // UpdatingUser is a global port, filled every update by a ReferenceDrive<User> reading the runner
        var update = Single(graph, "Update");
        var global = Assert.IsType<GlobalNodeValue>(update.Content!.Members["UpdatingUser"]);
        Assert.Null(global.Reference);
        Assert.False(global.HoldsValue);
        var filler = Assert.Single(graph.Nodes, node => node.Content?.DrivesCompanion?.NodeId == update.Id);
        Assert.Equal("ReferenceDrive<User>", filler.Type);
        Assert.Equal("UpdatingUser", filler.Content!.DrivesCompanion!.Port);
        Assert.Equal("GetActiveUserSelf", Source(graph, filler, "Target").Type);
        var skip = Assert.IsType<GlobalNodeValue>(update.Content.Members["SkipIfNull"]);
        Assert.Equal(true, ((LiteralExpression)skip.Value!).Value);

        Assert.Equal("ValueAdd<int>", Source(graph, graph.Nodes.First(node => node.Type == "WriteDynamicValueVariable<int>"), "Value").Type);
        Assert.Equal(2, graph.Impulses.Count);
    }

    [Fact]
    public void ANodeReferencePortIsWiredWhileAGlobalPortHoldsACompanion()
    {
        var graph = LowerFirstGraph("""
            object Counter {
              ValueField<int> as count
              graph Logic {
                runs HostUser()
                when ButtonEvents().Pressed {
                  ValueIncrement<int>(Variable = @count.Value)
                }
              }
            }
            """);

        var increment = Single(graph, "ValueIncrement<int>");
        Assert.False(increment.Content?.Members.ContainsKey("Variable") ?? false);
        var variable = Source(graph, increment, "Variable");
        Assert.Equal("ValueSource<int>", variable.Type);
        Assert.Equal(InputShape.Reference, graph.Reads.Single(read => read.Target == increment.Id && read.TargetPort == "Variable").Shape);
        Assert.Equal("count", Assert.IsType<GlobalNodeValue>(variable.Content!.Members["Source"]).Reference!.Id);
    }

    [Fact]
    public void WritesToAFieldGoThroughItsSourceNode()
    {
        var graph = LowerFirstGraph("""
            object Lamp {
              slot Bulb as bulb {
                ValueField<float> as level
              }
              graph Logic {
                runs HostUser()
                when ButtonEvents().Pressed {
                  @level.Value := @level.Value + 0.25
                  @bulb.Active := false
                }
              }
            }
            """);

        var writes = graph.Nodes.Where(node => node.Type.StartsWith("ValueWrite<", StringComparison.Ordinal)).ToList();
        Assert.Equal(["ValueWrite<float>", "ValueWrite<bool>"], writes.Select(node => node.Type));
        var variable = Source(graph, writes[0], "Variable");
        Assert.Equal("ValueSource<float>", variable.Type);
        Assert.Equal("level", ((GlobalNodeValue)variable.Content!.Members["Source"]).Reference!.Id);
        Assert.Equal(InputShape.Reference, graph.Reads.Single(read => read.Target == writes[0].Id && read.TargetPort == "Variable").Shape);

        // steps continue from the write's success output
        var chain = graph.Impulses.Single(wire => wire.Target == writes[1].Id);
        Assert.Equal((writes[0].Id, "OnWritten"), (chain.Source, chain.SourcePort));
    }
}
