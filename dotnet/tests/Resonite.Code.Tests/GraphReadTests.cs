using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Link;
using Resonite.Code.Lowering;
using Xunit.Abstractions;

namespace Resonite.Code.Tests;

/// <summary>A pushed graph reads back as a graph block that checks and lowers to the graph that was pushed.</summary>
public sealed class GraphReadTests(ITestOutputHelper output)
{
    private static readonly string DoorPath = Path.Combine(RepositoryPaths.Root, "examples", "sliding_door.rcode");

    private static Catalog TestCatalog => Catalog.Load(RepositoryPaths.TestCatalogPath);

    /// <summary>Pushes the text and returns what the session holds, the way a client reads it back.</summary>
    private static async Task<(ReadResult Read, Catalog Catalog, string Prefix)> PushAndRead(string source, FakeLinkHost? host = null)
    {
        var catalog = TestCatalog;
        var result = Checker.Check(source, catalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        var owned = host ?? new FakeLinkHost(catalog);
        try
        {
            using var client = await LinkClient.Connect(owned.Port, CancellationToken.None);
            const string Prefix = "RCode_read";
            var pushed = await client.Push(ObjectPush.Build(Assert.Single(result.Objects), catalog, "Root", Prefix, result));
            return (ObjectReader.Inspect(await client.ReadSlotJson(pushed.RootId), catalog, Prefix), catalog, Prefix);
        }
        finally
        {
            if (host is null)
                owned.Dispose();
        }
    }

    public static TheoryData<string> Sources => new()
    {
        DoorPath,
        Path.Combine(RepositoryPaths.Root, "fixtures", "link", "graph_round_trip.rcode"),
    };

    [Theory]
    [InlineData("index")]
    [InlineData("where")]
    [InlineData("external")]
    [InlineData("impulse")]
    public async Task ANodeSlotNamedAsAKeywordIsNotWrittenAsAName(string keyword)
    {
        var catalog = TestCatalog;
        const string Source = """
            object Lamp {
              TouchButton as press
              graph Glow {
                let level = $(Lamp/Total: float) + 1
                when ButtonEvents(Button = @press).Pressed {
                  $(Lamp/Total: float) := level * level
                }
              }
            }
            """;
        using var host = new FakeLinkHost(catalog);
        using var client = await LinkClient.Connect(host.Port, CancellationToken.None);
        var result = Checker.Check(Source, catalog);
        var pushed = await client.Push(ObjectPush.Build(Assert.Single(result.Objects), catalog, "Root", "RCode_read", result));
        var slot = (await client.ReadSlotJson(pushed.RootId)).ToJsonString().Replace("\"ValueAdd\"", $"\"{keyword}\"", StringComparison.Ordinal);
        Assert.Contains($"\"{keyword}\"", slot);
        var text = ObjectReader.Read(JsonNode.Parse(slot)!.AsObject(), catalog, "RCode_read");
        Assert.DoesNotContain($"let {keyword} ", text);
        Assert.False(Checker.Check(text, catalog).HasErrors, text);
    }

    [Fact]
    public async Task AGraphWithLetsOfNodesSavesItsOwnReadBack()
    {
        const string Source = """
            object Lamp {
              BoxMesh as shape { Size = float3(1, 1, 1) }
              SkinnedMeshRenderer as skin { Mesh = @shape; BlendShapeWeights = [0, 0] }
              BoxCollider { Size = float3(1, 1, 1) }
              TouchButton as press
              graph Glow {
                runs GetActiveUserSelf()
                let level = ValueInput<float>(Value = 2)
                let sum = ValueAdd<float>(A = level, B = 1)
                let on = ValueInput<bool>(Value = false)
                drive @skin.BlendShapeWeights[0] = sum
                drive @skin.BlendShapeWeights[1] = ValueAdd<float>(A = sum, B = level)
                when FireOnTrue(Condition = on).OnChanged {
                  if on {
                    $(Lamp/Count: int) := 1
                  }
                }
              }
            }
            """;
        var (read, catalog, _) = await PushAndRead(Source);
        output.WriteLine(read.Text);
        var live = Assert.Single(read.Graphs);
        Assert.Empty(live.Problems);
        Assert.Contains("let ", read.Text);

        Assert.Empty(Compare(Source, catalog, live.Shape));
        Assert.Empty(Compare(read.Text, catalog, live.Shape));
    }

    private static IReadOnlyList<string> Compare(string text, Catalog catalog, GraphShape live)
    {
        var result = Checker.Check(text, catalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings) + "\n" + text);
        var built = Assert.Single(GraphPlanner.Build(Assert.Single(result.Objects), result, catalog)).Shape;
        return GraphMatch.Differences(built, live, GraphMatch.Match(built, live));
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task AGraphReadsBackAsTheGraphThatWasPushed(string path)
    {
        var source = File.ReadAllText(path);
        var (read, catalog, _) = await PushAndRead(source);
        output.WriteLine(read.Text);
        var live = Assert.Single(read.Graphs);
        Assert.Empty(live.Problems);

        Assert.Empty(Compare(source, catalog, live.Shape));
        Assert.Empty(Compare(read.Text, catalog, live.Shape));
    }
}
