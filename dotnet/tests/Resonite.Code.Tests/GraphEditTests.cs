using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Link;

namespace Resonite.Code.Tests;

/// <summary>A pushed graph is edited in place, and what the text leaves alone keeps its ID.</summary>
public sealed class GraphEditTests
{
    private const string Prefix = "RCode_edit";
    private static readonly string RoundTripPath = Path.Combine(RepositoryPaths.Root, "fixtures", "link", "graph_round_trip.rcode");

    private static Catalog TestCatalog => Catalog.Load(RepositoryPaths.TestCatalogPath);

    private sealed record Session(FakeLinkHost Host, LinkClient Client, string RootId, Catalog Catalog) : IDisposable
    {
        public void Dispose()
        {
            Client.Dispose();
            Host.Dispose();
        }

        public async Task<JsonObject> Read() => await Client.ReadSlotJson(RootId);

        public async Task<ReadResult> Inspect() => ObjectReader.Inspect(await Read(), Catalog, Prefix);

        public async Task<EditResult> Edit(string text) => await Client.Edit(RootId, Checked(text, Catalog), Catalog, Prefix);
    }

    private static CheckResult Checked(string text, Catalog catalog)
    {
        var result = Checker.Check(text, catalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        return result;
    }

    private static async Task<Session> Push(string text)
    {
        var catalog = TestCatalog;
        var host = new FakeLinkHost(catalog);
        var client = await LinkClient.Connect(host.Port, CancellationToken.None);
        var result = Checked(text, catalog);
        var pushed = await client.Push(ObjectPush.Build(Assert.Single(result.Objects), catalog, "Root", Prefix, result));
        return new Session(host, client, pushed.RootId, catalog);
    }

    private static HashSet<string> ComponentIds(JsonObject slot)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonObject current)
        {
            foreach (var component in (current["components"] as JsonArray ?? []).OfType<JsonObject>())
                ids.Add(component["id"]!.GetValue<string>());
            foreach (var child in (current["children"] as JsonArray ?? []).OfType<JsonObject>())
                Walk(child);
        }

        Walk(slot);
        return ids;
    }

    private static string RoundTripSource => File.ReadAllText(RoundTripPath);

    /// <summary>The source with one piece replaced, failing unless the piece occurs once.</summary>
    private static string Replaced(string source, string piece, string replacement)
    {
        Assert.Equal(1, source.Split(piece).Length - 1);
        return source.Replace(piece, replacement, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadBackTextPushedAgainstAFreshSessionReadsBackAsTheSameText()
    {
        using var first = await Push(RoundTripSource);
        var text = (await first.Inspect()).Text;
        using var second = await Push(text);
        Assert.Equal(text, (await second.Inspect()).Text);
    }

    [Fact]
    public async Task ChangingAConstantRewritesOnlyThatNodeAndKeepsEveryID()
    {
        using var session = await Push(RoundTripSource);
        var before = ComponentIds(await session.Read());

        var result = await session.Edit(Replaced(RoundTripSource, "Interval = 2", "Interval = 5"));

        Assert.Equal(0, result.NodesAdded);
        Assert.Equal(0, result.NodesRemoved);
        Assert.Equal(1, result.MembersUpdated);
        Assert.Equal(before, ComponentIds(await session.Read()));
        Assert.Contains("Interval = 5", (await session.Inspect()).Text);
    }

    [Fact]
    public async Task AnEditedTextReadsBackAsItself()
    {
        using var session = await Push(RoundTripSource);
        var edited = Replaced(RoundTripSource, "$(Kit/Count: int) := total + total", "$(Kit/Count: int) := total + total + total");

        await session.Edit(edited);

        var read = await session.Inspect();
        var editedResult = Checked(edited, session.Catalog);
        var built = Assert.Single(GraphPlanner.Build(Assert.Single(editedResult.Objects), editedResult, session.Catalog)).Shape;
        var live = Assert.Single(read.Graphs).Shape;
        Assert.Empty(GraphMatch.Differences(built, live, GraphMatch.Match(built, live)));
    }

    [Fact]
    public async Task AddingAStepKeepsTheOldNodesAndAddsNew()
    {
        using var session = await Push(RoundTripSource);
        var before = ComponentIds(await session.Read());

        var result = await session.Edit(Replaced(RoundTripSource, "$(Kit/Count: int) := total + total", "$(Kit/Count: int) := total + total\n        $(Kit/Running: bool) := true"));

        Assert.True(result.NodesAdded > 0);
        Assert.Equal(0, result.NodesRemoved);
        Assert.True(before.IsSubsetOf(ComponentIds(await session.Read())));
    }

    [Fact]
    public async Task RemovingAnEventRemovesOnlyItsNodes()
    {
        using var session = await Push(RoundTripSource);
        var before = ComponentIds(await session.Read());
        const string Event = "      when SecondsTimer(Interval = 2).OnUpdate {\n        $(Kit/Count: int) := total + total\n      }\n";

        var result = await session.Edit(Replaced(RoundTripSource, Event, ""));

        Assert.True(result.NodesRemoved > 0);
        Assert.True(result.NodesKept > 0);
        var after = ComponentIds(await session.Read());
        Assert.True(after.IsSubsetOf(before));
        Assert.True(after.Count < before.Count);
        Assert.DoesNotContain("SecondsTimer", (await session.Inspect()).Text);
    }

    [Fact]
    public async Task AnEditThatChangesNothingWritesNothing()
    {
        using var session = await Push(RoundTripSource);

        var result = await session.Edit((await session.Inspect()).Text);

        Assert.Equal(0, result.NodesAdded);
        Assert.Equal(0, result.NodesRemoved);
        Assert.Equal(0, result.MembersUpdated);
    }

    [Fact]
    public async Task ADifferentGraphIsReportedAsDifferent()
    {
        using var session = await Push(RoundTripSource);
        var live = Assert.Single((await session.Inspect()).Graphs).Shape;
        var changed = Checked(Replaced(RoundTripSource, "Interval = 2", "Interval = 5"), session.Catalog);
        var built = Assert.Single(GraphPlanner.Build(Assert.Single(changed.Objects), changed, session.Catalog)).Shape;

        Assert.NotEmpty(GraphMatch.Differences(built, live, GraphMatch.Match(built, live)));
    }

    [Fact]
    public async Task ALongerArrayIsRefusedWithTheEngineReason()
    {
        const string Source = "object \"Mesh\" as mesh {\n  slot Part {\n    BoxArrayMesh\n  }\n}\n";
        using var session = await Push(Source);

        var exception = await Assert.ThrowsAsync<LinkException>(() => session.Edit(Replaced(Source, "BoxArrayMesh", "BoxArrayMesh {\n      Points = [float3(0, 0, 0)]\n    }")));

        Assert.Contains("SyncArray.SetFrom", exception.Message);
        Assert.Contains("Points", exception.Message);
    }

    [Fact]
    public async Task ADrivenPropertyTheTextDisagreesWithIsLeftToItsDrive()
    {
        using var session = await Push(RoundTripSource);

        var result = await session.Edit(Replaced(RoundTripSource, "slot Panel as panel {", "slot Panel as panel {\n    Position = float3(9, 9, 9)"));

        Assert.Equal(0, result.MembersUpdated);
    }

    [Fact]
    public async Task APropertyNothingDrivesIsRefusedWhenItDiffers()
    {
        using var session = await Push(RoundTripSource);

        var exception = await Assert.ThrowsAsync<LinkException>(() => session.Edit(Replaced(RoundTripSource, "slot Pad {", "slot Pad {\n    Position = float3(9, 9, 9)")));

        Assert.Contains("Position", exception.Message);
    }

    [Fact]
    public async Task AddingAComponentIsRefused()
    {
        const string Source = "object \"Mesh\" as mesh {\n  slot Part {\n    BoxMesh\n  }\n}\n";
        using var session = await Push(Source);

        var exception = await Assert.ThrowsAsync<LinkException>(() => session.Edit(Replaced(Source, "BoxMesh", "BoxMesh\n    BoxCollider")));

        Assert.Contains("component", exception.Message);
    }
}

/// <summary>The comparison an edit makes between what it would write and what the engine answers.</summary>
public sealed class LinkJsonTests
{
    [Fact]
    public void AFloatMatchesTheDoubleTheEngineAnswersWithForIt()
    {
        var wanted = new JsonObject { ["$type"] = "float3", ["value"] = new JsonObject { ["x"] = 0.8f, ["y"] = 1.2f, ["z"] = 0f } };
        var live = JsonNode.Parse("""{"$type":"float3","id":"ID1","value":{"x":0.800000011920929,"y":1.2000000476837158,"z":0.0}}""");

        Assert.True(LinkJson.Contains(wanted, live));
    }

    [Fact]
    public void ASlotFieldTheEngineAnswersWithoutATypeStillMatches()
    {
        var wanted = new JsonObject { ["$type"] = "float3", ["value"] = new JsonObject { ["x"] = 0.8f, ["y"] = 1.2f, ["z"] = 0f } };

        Assert.True(LinkJson.Contains(wanted, JsonNode.Parse("""{"value":{"x":0.8,"y":1.2,"z":0},"id":"Reso_14B"}""")));
        Assert.False(LinkJson.Contains(wanted, JsonNode.Parse("""{"value":{"x":0.9,"y":1.2,"z":0},"id":"Reso_14B"}""")));
    }

    [Fact]
    public void ADifferentNumberOrATypeIsNotContained()
    {
        var wanted = new JsonObject { ["$type"] = "float", ["value"] = 0.8f };

        Assert.False(LinkJson.Contains(wanted, JsonNode.Parse("""{"$type":"float","value":0.9}""")));
        Assert.False(LinkJson.Contains(wanted, JsonNode.Parse("""{"$type":"double","value":0.8}""")));
    }
}
