using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Cli;
using Resonite.Code.Link;
using Xunit.Abstractions;

namespace Resonite.Code.Tests;

/// <summary>The UDP announce port is one per machine, so tests that listen on it never run side by side.</summary>
[CollectionDefinition(nameof(AnnouncePort), DisableParallelization = true)]
public sealed class AnnouncePort;

[Collection(nameof(AnnouncePort))]
public sealed class LinkTests(ITestOutputHelper output)
{
    private const string LinkSessionVariable = "RESONITE_CODE_LINK_SESSION";

    private static readonly string RoundTripPath = Path.Combine(RepositoryPaths.Root, "fixtures", "link", "round_trip.rcode");

    private static readonly string DoorPath = Path.Combine(RepositoryPaths.Root, "examples", "sliding_door.rcode");

    private static Catalog TestCatalog => Catalog.Load(RepositoryPaths.TestCatalogPath);

    private static ObjectModel Checked(string text, Catalog catalog)
    {
        var result = Checker.Check(text, catalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        return Assert.Single(result.Objects);
    }

    [Fact]
    public async Task AnnouncedSessionIsHeardWithItsPort()
    {
        var (name, id) = UniqueSession("Link Test World");
        using var announcer = new Announcer(name, id, 43210);
        var sessions = await SessionFinder.Listen(TimeSpan.FromSeconds(5), name, TimeSpan.FromMilliseconds(200), CancellationToken.None, IPAddress.Loopback);
        var heard = Assert.Single(sessions, session => session.Name == name);
        Assert.Equal(43210, heard.Port);
        Assert.Equal(id, heard.Id);
    }

    [Fact]
    public async Task ClosedSessionIsForgotten()
    {
        var (name, id) = UniqueSession("Closing World");
        using (new Announcer(name, id, 43211))
            Assert.Contains(await SessionFinder.Listen(TimeSpan.FromSeconds(5), name, TimeSpan.FromMilliseconds(200), CancellationToken.None, IPAddress.Loopback), session => session.Id == id);

        // linkPort < 0 is the engine's "this session closed" (LinkSessionListener.Decode).
        using var closing = new Announcer(name, id, -1);
        var sessions = await SessionFinder.Listen(TimeSpan.FromSeconds(1), name, TimeSpan.FromMilliseconds(200), CancellationToken.None, IPAddress.Loopback);
        Assert.DoesNotContain(sessions, session => session.Id == id);
    }

    [Fact]
    public void OneSessionConnectsAloneAndSeveralNeedAName()
    {
        FoundSession first = new("Alpha", "a", 1), second = new("Beta", "b", 2);
        Assert.Equal(first, SessionFinder.Choose([first], null).Session);
        Assert.Null(SessionFinder.Choose([], null).Session);
        Assert.Contains("--session", SessionFinder.Choose([first, second], null).Problem);
        Assert.Equal(second, SessionFinder.Choose([first, second], "beta").Session);
        Assert.Contains("'Alpha'", SessionFinder.Choose([first, second], "Gamma").Problem);
    }

    [Fact]
    public void EulerMatchesTheEngineQuaternion()
    {
        // Elements.Core floatQ.Euler(0, 90, 0) is a quarter turn about Y, and (90, 0, 0) one about X.
        var yaw = LinkValues.EulerQuaternion(0, 90, 0);
        Assert.Equal([0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5)], yaw, new ToleranceComparer());
        var pitch = LinkValues.EulerQuaternion(90, 0, 0);
        Assert.Equal([Math.Sqrt(0.5), 0, 0, Math.Sqrt(0.5)], pitch, new ToleranceComparer());
        var both = LinkValues.EulerQuaternion(30, 60, 0);
        Assert.Equal([0.2241438680420134, 0.4829629131445341, -0.12940952255126037, 0.8365163037378079], both, new ToleranceComparer());
    }

    [Fact]
    public void PlanAddsParentsFirstAndWritesValuesInTheLinkShapes()
    {
        var catalog = TestCatalog;
        var plan = ObjectPush.Build(Checked(File.ReadAllText(RoundTripPath), catalog), catalog, "Root", "RCode_test");
        var operations = plan.Operations.Select(operation => operation!.AsObject()).ToList();

        var added = new HashSet<string> { "Root" };
        foreach (var operation in operations)
        {
            if (operation["$type"]!.GetValue<string>() == "addSlot")
            {
                Assert.Contains(operation["data"]!["parent"]!["targetId"]!.GetValue<string>(), added);
                added.Add(operation["data"]!["id"]!.GetValue<string>());
            }
            else
            {
                Assert.Contains(operation["containerSlotId"]!.GetValue<string>(), added);
            }
        }

        Assert.Equal("RCode_test_kit", plan.RootId);
        var root = operations[0]["data"]!;
        Assert.Equal(2.0, root["scale"]!["value"]!["y"]!.GetValue<double>());
        Assert.Equal("link \"test\"", root["tag"]!["value"]!.GetValue<string>());

        JsonObject Component(string id) => operations.Single(operation => operation["data"]?["id"]?.GetValue<string>() == id)["data"]!.AsObject();
        Assert.Equal("[FrooxEngine]FrooxEngine.BoxMesh", Component("RCode_test_mesh")["componentType"]!.GetValue<string>());
        Assert.Equal("[FrooxEngine]FrooxEngine.DynamicValueVariable<int>", Component("RCode_test_count")["componentType"]!.GetValue<string>());
        var profile = Component("RCode_test_mesh")["members"]!["Profile"]!;
        Assert.Equal("enum", profile["$type"]!.GetValue<string>());
        Assert.Equal("ColorProfile", profile["enumType"]!.GetValue<string>());
        var tint = Component("RCode_test_tab")["members"]!["ColorDrivers"]!["elements"]![0]!["members"]!["TintColorMode"]!;
        Assert.Equal("Direct", tint["value"]!.GetValue<string>());
        Assert.Equal("ColorMode", tint["enumType"]!.GetValue<string>());
        var albedo = Component("RCode_test_material")["members"]!["AlbedoColor"]!;
        Assert.Equal("sRGB", albedo["value"]!["profile"]!.GetValue<string>());

        // SyncPlayback goes as ResoniteLink's "playback" member, which WritePlayback applies field by field.
        var player = operations.Single(operation => operation["data"]?["componentType"]?.GetValue<string>() == "[FrooxEngine]FrooxEngine.AudioClipPlayer")["data"]!;
        Assert.Equal("""{"$type":"playback","play":false,"loop":true,"position":0,"speed":2}""", player["members"]!["playback"]!.ToJsonString());

        // A drive of a slot field names the field's own ID, which the slot is added with.
        var panel = operations.Single(operation => operation["data"]?["id"]?.GetValue<string>() == "RCode_test_panel")["data"]!;
        Assert.Equal("RCode_test_panel.Position", panel["position"]!["id"]!.GetValue<string>());

        // a reference to an unset field, a list element or a list element's member waits for the second batch
        Assert.Equal(
            ["Source -> RCode_test_unset.Value", "Target -> RCode_test_material.Smoothness", "TargetField -> RCode_test_face.BlendShapeWeights[1]", "TargetField -> RCode_test_tab.ColorDrivers[0].HighlightColor"],
            plan.Deferred.Select(member => $"{member.MemberName} -> {Assert.Single(member.Targets).Placeholder}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PushThenReadBackIsEqual()
    {
        var catalog = TestCatalog;
        using var host = new FakeLinkHost(catalog);
        var source = Checked(File.ReadAllText(RoundTripPath), catalog);
        var prefix = ObjectPush.NewPrefix();

        using var client = await LinkClient.Connect(host.Port, CancellationToken.None);
        Assert.Equal("fake-session", client.Session.UniqueSessionId);
        var pushed = await client.Push(ObjectPush.Build(source, catalog, "Root", prefix));
        Assert.Equal(4, pushed.DeferredMembers);

        var text = ObjectReader.Read(await client.ReadSlotJson(pushed.RootId), catalog, prefix);
        output.WriteLine(text);
        var readBack = Checked(text, catalog);
        Assert.Empty(PushVerification.Differences(source, readBack, catalog));
    }

    [Fact]
    public void VerificationSeesAChangedValue()
    {
        var catalog = TestCatalog;
        var text = File.ReadAllText(RoundTripPath);
        var source = Checked(text, catalog);
        Assert.Empty(PushVerification.Differences(source, Checked(text, catalog), catalog));

        var changed = Checked(text.Replace("Metallic = 0.25", "Metallic = 0.5", StringComparison.Ordinal), catalog);
        Assert.Contains(PushVerification.Differences(source, changed, catalog), difference => difference.Contains("Metallic", StringComparison.Ordinal));
        var rotated = Checked(text.Replace("euler(0, 90, 0)", "euler(0, 91, 0)", StringComparison.Ordinal), catalog);
        Assert.Contains(PushVerification.Differences(source, rotated, catalog), difference => difference.Contains("Rotation", StringComparison.Ordinal));
        var rewired = Checked(text.Replace("Materials = [@material, @material]", "Materials = [@material]", StringComparison.Ordinal), catalog);
        Assert.Contains(PushVerification.Differences(source, rewired, catalog), difference => difference.Contains("Materials", StringComparison.Ordinal));
    }

    [Fact]
    public void AnArrayLongerThanTheNewComponentsIsRefusedBeforeAnythingIsSent()
    {
        var catalog = TestCatalog;
        var text = File.ReadAllText(RoundTripPath);
        var withPoints = text.Replace("Points = []", "Points = [float3(0, 0, 0), float3(1, 2, 3)]", StringComparison.Ordinal);
        Assert.NotEqual(text, withPoints);

        var refusal = Assert.Throws<LinkException>(() => ObjectPush.Build(Checked(withPoints, catalog), catalog, "Root", "RCode_array"));
        Assert.Contains("Points holds 2 value(s)", refusal.Message);
        Assert.Contains("SyncArray.SetFrom", refusal.Message);
        var empty = ObjectPush.Build(Checked(text, catalog), catalog, "Root", "RCode_array").Operations
            .Single(operation => operation!["data"]?["componentType"]?.GetValue<string>() == "[FrooxEngine]FrooxEngine.BoxArrayMesh")!["data"]!;
        Assert.Equal("""{"$type":"float3[]","values":[]}""", empty["members"]!["Points"]!.ToJsonString());
    }

    [Fact]
    public void PointArraysAreRefusedBeforeAnythingIsSentBecauseResoniteLinkHasNoArrayOfThem()
    {
        var catalog = TestCatalog;
        var text = File.ReadAllText(RoundTripPath).Replace("BoxArrayMesh { Points = [] }",
            "BoxArrayMesh { Points = [] }\n    StripeMesh { Points = [StripePoint(float3(0, 0, 0), euler(0, 0, 0), 0.1)] }", StringComparison.Ordinal);
        var refusal = Assert.Throws<LinkException>(() => ObjectPush.Build(Checked(text, catalog), catalog, "Root", "RCode_points"));
        Assert.Contains("is an array of StripePoint", refusal.Message);
    }

    [Fact]
    public async Task AFailedPushIsRemovedAgain()
    {
        var catalog = TestCatalog;
        using var host = new FakeLinkHost(catalog) { RefusedComponentType = "[FrooxEngine]FrooxEngine.BoxCollider" };
        using var client = await LinkClient.Connect(host.Port, CancellationToken.None);
        var plan = ObjectPush.Build(Checked(File.ReadAllText(RoundTripPath), catalog), catalog, "Root", "RCode_refused");

        var failure = await Assert.ThrowsAsync<LinkException>(() => client.Push(plan));
        Assert.Contains("Failed to resolve type", failure.Message);
        Assert.False(host.HasSlot(plan.RootId));
    }

    [Fact]
    public void CommandLineVerifiesObjectsAndGraphsAndRemovesThem()
    {
        using var host = new FakeLinkHost(TestCatalog);
        var port = host.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var file in new[] { RoundTripPath, DoorPath })
        {
            Assert.Equal(Program.Clean, Run(["link", "verify", file, "--port", port, "--catalog", RepositoryPaths.TestCatalogPath], out var verified));
            var line = Assert.Single(verified.Split('\n'), text => text.StartsWith("verified object", StringComparison.Ordinal));
            Assert.EndsWith("0 difference(s)", line.TrimEnd());
            Assert.False(host.HasSlot(line.Split("slot ")[1].Split(',')[0]));
            Assert.Contains(file == DoorPath ? "1 graph(s) with " : "0 graph(s) with 0 node(s)", line);
        }
    }

    [Theory]
    [InlineData("push")]
    [InlineData("verify")]
    public void ARefusedArrayInALaterObjectStopsTheWholeFileBeforeAnythingIsSent(string command)
    {
        using var host = new FakeLinkHost(TestCatalog);
        var port = host.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var file = Path.Combine(Path.GetTempPath(), $"rcode-array-{Guid.NewGuid():N}.rcode");
        File.WriteAllText(file, File.ReadAllText(DoorPath) + "\n" + File.ReadAllText(RoundTripPath)
            .Replace("Points = []", "Points = [float3(0, 0, 0)]", StringComparison.Ordinal));
        try
        {
            var slots = host.SlotCount;
            Assert.Equal(Program.FoundErrors, Run(["link", command, file, "--port", port, "--catalog", RepositoryPaths.TestCatalogPath], out var printed));
            Assert.DoesNotContain("pushed object", printed);
            Assert.DoesNotContain("verified object", printed);
            Assert.Contains("SyncArray.SetFrom", printed);
            Assert.Equal(slots, host.SlotCount);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("[FrooxEngine]FrooxEngine.BoxCollider", "BoxCollider")]
    [InlineData("[ProtoFluxBindings]FrooxEngine.ProtoFlux.Runtimes.Execution.Nodes.FrooxEngine.Interaction.ButtonEvents", "ButtonEvents")]
    public void VerifyReportsAComponentTheSessionLost(string unread, string named)
    {
        using var host = new FakeLinkHost(TestCatalog) { UnreadComponentType = unread };
        var port = host.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(Program.FoundErrors, Run(["link", "verify", DoorPath, "--port", port, "--catalog", RepositoryPaths.TestCatalogPath, "--keep"], out var verified));
        Assert.Contains(verified.Split('\n'), line => line.StartsWith("  ", StringComparison.Ordinal) && line.Contains(named, StringComparison.Ordinal));
        var slot = verified.Split("slot ")[1].Split(',')[0];
        Assert.True(host.HasSlot(slot));
    }

    [Fact]
    public void CommandLinePushesAndReads()
    {
        using var host = new FakeLinkHost(TestCatalog);
        var port = host.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(Program.Clean, Run(["link", "push", RoundTripPath, "--port", port, "--catalog", RepositoryPaths.TestCatalogPath], out var pushed));
        var line = Assert.Single(pushed.Split('\n'), text => text.StartsWith("pushed object", StringComparison.Ordinal));
        var slot = line.Split("slot ")[1].Split(',')[0];
        var prefix = line.Split("prefix ")[1].Split(',')[0];

        Assert.Equal(Program.Clean, Run(["link", "read", slot, "--port", port, "--prefix", prefix, "--catalog", RepositoryPaths.TestCatalogPath], out var read));
        Assert.StartsWith("object \"Link Round Trip\" as kit {", read, StringComparison.Ordinal);
        Assert.Equal(Program.Misuse, Run(["link", "push", RoundTripPath, "--port", port, "--session", "x"], out _));
    }

    [Theory]
    [InlineData("push")]
    [InlineData("verify")]
    [InlineData("edit")]
    public void AModuleFileThatDoesNotParseIsMisuse(string command)
    {
        var modules = Path.Combine(Path.GetTempPath(), $"rcode-modules-{Guid.NewGuid():N}.rcode");
        File.WriteAllText(modules, "module Broken {\n  in in\n");
        try
        {
            string[] slot = command == "edit" ? ["Root"] : [];
            var arguments = new[] { "link", command }.Concat(slot).Append(DoorPath).Concat(["--port", "1", "--modules", modules, "--catalog", RepositoryPaths.TestCatalogPath]);
            Assert.Equal(Program.Misuse, Run([.. arguments], out var printed));
            Assert.Contains("does not parse", printed);
        }
        finally
        {
            File.Delete(modules);
        }
    }

    [Fact]
    public async Task AFieldNamedOnlyInsideADictionaryGetsAnId()
    {
        var json = JsonNode.Parse(File.ReadAllText(RepositoryPaths.TestCatalogPath))!;
        json["components"]!["BipedRig"]!["members"]!["Watched"] = JsonNode.Parse("""{ "kind": "dictionary", "keyType": "BodyNode", "value": { "kind": "reference", "target": "IField<float>" } }""");
        var path = Path.Combine(Path.GetTempPath(), $"rcode-catalog-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json.ToJsonString());
        try
        {
            var catalog = Catalog.Load(path);
            var model = Checked("""
                object Rig {
                  PBS_Metallic as mat { Metallic = 0.5 }
                  BipedRig { Watched = { Hips: @mat.Metallic } }
                }
                """, catalog);
            using var host = new FakeLinkHost(catalog);
            using var client = await LinkClient.Connect(host.Port, CancellationToken.None);
            await client.Push(ObjectPush.Build(model, catalog, "Root", ObjectPush.NewPrefix()));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Runs only against RESONITE_CODE_LINK_SESSION, so a test never builds into a world nobody chose.</summary>
    [EnvironmentFact(LinkSessionVariable)]
    public async Task LiveSessionPushThenReadBackIsEqual()
    {
        var sessionName = Environment.GetEnvironmentVariable(LinkSessionVariable);
        var catalogPath = Environment.GetEnvironmentVariable(Program.CatalogVariable);
        Assert.False(string.IsNullOrEmpty(catalogPath), $"{Program.CatalogVariable} names the catalog of the running engine");
        var catalog = Catalog.Load(catalogPath!);
        var sessions = await SessionFinder.Listen(SessionFinder.DefaultWait, sessionName, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        var (session, problem) = SessionFinder.Choose(sessions, sessionName);
        Assert.True(session is not null, problem);

        var source = Checked(File.ReadAllText(RoundTripPath), catalog);
        var prefix = ObjectPush.NewPrefix();
        using var client = await LinkClient.Connect(session!.Port, CancellationToken.None);
        var pushed = await client.Push(ObjectPush.Build(source, catalog, "Root", prefix));
        try
        {
            var text = ObjectReader.Read(await client.ReadSlotJson(pushed.RootId), catalog, prefix);
            output.WriteLine(text);
            Assert.Empty(PushVerification.Differences(source, Checked(text, catalog), catalog));
        }
        finally
        {
            await client.RemoveSlot(pushed.RootId);
        }
    }

    private static int Run(string[] arguments, out string standardOutput)
    {
        var outputWriter = new StringWriter();
        var errorWriter = new StringWriter();
        var code = Program.Run(arguments, outputWriter, errorWriter);
        standardOutput = outputWriter.ToString() + errorWriter;
        return code;
    }

    private sealed class ToleranceComparer : IEqualityComparer<double>
    {
        public bool Equals(double left, double right) => Math.Abs(left - right) < 1e-9;

        public int GetHashCode(double value) => 0;
    }

    /// <summary>Another run on the machine shares UDP 12512, so a fixed id would hear its sessions as ours.</summary>
    private static (string Name, string Id) UniqueSession(string world)
    {
        var run = Guid.NewGuid().ToString("N");
        return ($"{world} {run}", $"session-{run}");
    }

    /// <summary>The LAN announcer's datagram, every 100 ms instead of the engine's 10 s</summary>
    private sealed class Announcer : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public Announcer(string name, string id, int port)
        {
            var datagram = Encoding.UTF8.GetBytes(new JsonObject { ["sessionName"] = name, ["sessionID"] = id, ["linkPort"] = port }.ToJsonString());
            _loop = Task.Run(async () =>
            {
                using var sender = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                while (!_stop.IsCancellationRequested)
                {
                    await sender.SendAsync(datagram, new IPEndPoint(IPAddress.Loopback, SessionFinder.AnnouncePort));
                    await Task.Delay(100);
                }
            });
        }

        public void Dispose()
        {
            _stop.Cancel();
            _loop.Wait();
        }
    }
}
