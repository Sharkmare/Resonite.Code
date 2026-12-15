using System.Text.Json.Nodes;
using Resonite.Code.CatalogGenerator;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Xunit.Abstractions;

namespace Resonite.Code.Tests;

/// <summary>The catalog generated once from the install the tests find; without one the tests pass empty unless RESONITE_CODE_REQUIRE_INSTALL=1.</summary>
public sealed class GeneratedCatalogFixture
{
    public const string RequireVariable = "RESONITE_CODE_REQUIRE_INSTALL";

    public GeneratedCatalogFixture()
    {
        var directory = EngineInstall.FindDirectory(null);
        if (directory is null)
            return;
        using var install = EngineInstall.Open(directory);
        (Json, Report) = CatalogGenerator.CatalogGenerator.Generate(install);
        Catalog = Catalogs.Catalog.Parse(CatalogGenerator.CatalogGenerator.Serialize(Json));
    }

    public JsonObject? Json { get; }

    public GenerationReport? Report { get; }

    public Catalog? Catalog { get; }

    public bool Missing(ITestOutputHelper output)
    {
        if (Catalog is not null)
            return false;
        Assert.True(Environment.GetEnvironmentVariable(RequireVariable) != "1", $"no Resonite install found and {RequireVariable}=1");
        output.WriteLine("no Resonite install found: this test checked nothing");
        return true;
    }
}

public sealed class CatalogGeneratorTests(GeneratedCatalogFixture generated, ITestOutputHelper output) : IClassFixture<GeneratedCatalogFixture>
{
    [Fact]
    public void TheTestCatalogAgreesWithTheEngineEntryByEntry()
    {
        if (generated.Missing(output))
            return;
        var differences = CatalogComparison.Differences(TestCatalog.Instance, generated.Catalog!);
        Assert.True(differences.Count == 0, string.Join("\n", differences));
        output.WriteLine($"{TestCatalog.Instance.Types.Count} types, {TestCatalog.Instance.Components.Count} components, {TestCatalog.Instance.Nodes.Count} nodes agree");
    }

    [Fact]
    public void TheGeneratedCatalogHasEveryKindOfEntryAndLeavesNothingUnplaced()
    {
        if (generated.Missing(output))
            return;
        var catalog = generated.Catalog!;
        var report = generated.Report!;
        foreach (var line in report.Lines())
            output.WriteLine(line);
        Assert.Empty(report.UnclassifiedMembers);
        Assert.Empty(report.NodesWithoutRuntimeType);
        Assert.Empty(report.UnreadVersions);
        Assert.True(catalog.Components.Count > 1000, $"{catalog.Components.Count} components");
        Assert.True(catalog.Nodes.Count > 1000, $"{catalog.Nodes.Count} nodes");
        Assert.Contains(catalog.Nodes.Values, node => node.Fires?.By == "change");
        Assert.Contains(catalog.Nodes.Values, node => node.Fires?.By == "update");
        Assert.All(Enum.GetValues<MemberKind>(), kind => Assert.Contains(catalog.Components.Values, component => component.Members.Values.Any(member => member.Kind == kind)));
    }

    [Fact]
    public void NestedComponentsGlobalPortsAndComponentConstraintsAreRead()
    {
        if (generated.Missing(output))
            return;
        var catalog = generated.Catalog!;
        var proxyCollisions = generated.Report!.Collisions.Where(collision => collision.Contains("+Proxy", StringComparison.Ordinal)).ToList();
        Assert.True(proxyCollisions.Count == 0, string.Join("\n", proxyCollisions));
        Assert.Equal(["T"], catalog.Components["FieldDriveBase.Proxy<T>"].TypeParameters);
        Assert.Equal(["T"], catalog.Components["ReferenceDrive.Proxy<T>"].TypeParameters);
        Assert.Equal(["Source"], catalog.Nodes["ElementSource<T>"].Globals);
        Assert.Equal(["VariableName"], catalog.Nodes["DynamicVariableValueInput<T>"].Globals);
        Assert.Empty(catalog.Nodes["ValueWrite<T>"].Globals);
        Assert.Equal("class", catalog.Components["ReferenceField<T>"].TypeConstraints?["T"]);
        Assert.Null(catalog.Components["ValueField<T>"].TypeConstraints);
    }

    [Fact]
    public void NestedTypesAreNamedThroughTheirDeclaringTypesSoNoTwoShareAName()
    {
        if (generated.Missing(output))
            return;
        var catalog = generated.Catalog!;
        Assert.True(generated.Report!.TypeCollisions.Count == 0, string.Join("\n", generated.Report.TypeCollisions));
        Assert.Contains("Direct", catalog.Types["InteractionElement.ColorMode"].Values!);
        Assert.Contains("PerParticle", catalog.Types["PointClusterMesh.ColorMode"].Values!);
        Assert.False(catalog.Types.ContainsKey("ColorMode"));
        Assert.Equal("InteractionElement.ColorMode", catalog.SyncObjects["InteractionElement.ColorDriver"].Members["TintColorMode"].Type);
    }

    [Fact]
    public void WhatALifecycleMethodAddsToItsOwnSlotIsReadWithWhen()
    {
        if (generated.Missing(output))
            return;
        var catalog = generated.Catalog!;
        string Attaches(string component) =>
            string.Join(", ", (catalog.Components[component].Attaches ?? []).Select(attached => $"{attached.Component} {attached.When}"));
        Assert.Equal("RectTransform missing", Attaches("Button"));
        Assert.Contains("BoxCollider always", Attaches("Canvas"));
        Assert.Contains("Image conditional", Attaches("Mask"));
        Assert.Equal("Skybox conditional, GradientSkyMaterial conditional", Attaches("ColorSky"));
        Assert.Contains("AtlasInfo conditional", Attaches("BillboardBrushTool"));
        Assert.Contains("Grabbable missing", Attaches("BillboardBrushTool"));
        Assert.Equal("", Attaches("UserspacePointer"));
        Assert.Equal("", Attaches("RectTransform"));
        output.WriteLine($"{catalog.Components.Values.Count(component => component.Attaches is { Count: > 0 })} components add to their own slot");
    }

    [Fact]
    public void ANameTwoTypesWouldShareIsReportedAndTheFirstKept()
    {
        var used = new CatalogGenerator.UsedTypes();
        Assert.True(used.TryAdd("Mode", typeof(DayOfWeek)));
        Assert.False(used.TryAdd("Mode", typeof(DayOfWeek)));
        Assert.Empty(used.Collisions);
        Assert.False(used.TryAdd("Mode", typeof(DateTimeKind)));
        Assert.Equal(typeof(DayOfWeek), used["Mode"]);
        Assert.Equal(["Mode: System.DayOfWeek and System.DateTimeKind"], used.Collisions);
    }

    [Fact]
    public void TheExamplesCheckCleanAgainstTheGeneratedCatalog()
    {
        if (generated.Missing(output))
            return;
        foreach (var path in Directory.EnumerateFiles(RepositoryPaths.Examples, "*.rcode"))
        {
            var result = Checker.Check(File.ReadAllText(path), generated.Catalog!);
            Assert.True(result.Findings.Count == 0, $"{Path.GetFileName(path)}: " + string.Join("; ", result.Findings));
        }
    }

    /// <summary>The comparison can fail: a test catalog that disagrees with the engine in each way is caught.</summary>
    [Theory]
    [InlineData("\"type\": \"float3\"\n        },\n        \"UVScale\"", "\"type\": \"float2\"\n        },\n        \"UVScale\"", "component BoxMesh member Size")]
    [InlineData("FrooxEngine.BoxCollider\",\n      \"version\": 1,", "FrooxEngine.BoxCollider\",\n      \"version\": 2,", "component BoxCollider version")]
    [InlineData("\"OnTrue\",\n        \"OnFalse\"", "\"OnFalse\",\n        \"OnTrue\"", "node If impulseOutputs")]
    [InlineData("\"Trigger\",\n        \"StaticTrigger\",", "\"StaticTrigger\",\n        \"Trigger\",", "type ColliderType values")]
    [InlineData("\"runner\": \"UpdatingUser\"\n      },\n      \"globals\": [\n        \"UpdatingUser\",\n        \"SkipIfNull\"\n      ]\n    },\n    \"If\"", "\"runner\": \"OnlyForUser\"\n      },\n      \"globals\": [\n        \"UpdatingUser\",\n        \"SkipIfNull\"\n      ]\n    },\n    \"If\"", "node SecondsTimer fires")]
    [InlineData("\"globals\": [\n        \"Button\"\n      ]", "\"globals\": []", "node ButtonEvents globals")]
    [InlineData("\"T\": \"unmanaged\"\n      },\n      \"validTypes\": [\n        \"float\",\n        \"double\",\n        \"float2\",", "\"T\": \"unmanaged\"\n      },\n      \"validTypes\": [\n        \"bool\",\n        \"double\",\n        \"float2\",", "node ValueSmoothLerp<T> validTypes")]
    [InlineData("\"AcceptPhysicalTouch\": {\n          \"kind\": \"field\",\n          \"type\": \"bool\"\n        },\n        \"Pressed\": {\n          \"kind\": \"delegate\",\n          \"type\": \"ButtonEventHandler\",\n          \"signature\": \"(IButton,ButtonEventData)\"", "\"AcceptPhysicalTouch\": {\n          \"kind\": \"field\",\n          \"type\": \"bool\"\n        },\n        \"Pressed\": {\n          \"kind\": \"delegate\",\n          \"type\": \"ButtonEventHandler\",\n          \"signature\": \"(IButton)\"", "component TouchButton member Pressed")]
    [InlineData("\"keyType\": \"BodyNode\"", "\"keyType\": \"Slot\"", "component BipedRig member Bones")]
    [InlineData("\"Position\": {\n          \"kind\": \"field\",\n          \"type\": \"float\"\n        },\n        \"Value\": {\n          \"kind\": \"field\",\n          \"type\": \"T\"", "\"Position\": {\n          \"kind\": \"field\",\n          \"type\": \"double\"\n        },\n        \"Value\": {\n          \"kind\": \"field\",\n          \"type\": \"T\"", "syncObject ValueGradientDriver.Point<T> member Position")]
    [InlineData("\"component\": \"BoxCollider\",\n          \"when\": \"always\"", "\"component\": \"BoxCollider\",\n          \"when\": \"missing\"", "component Canvas attaches")]
    public void ADisagreementIsReported(string original, string changed, string expected)
    {
        var text = File.ReadAllText(RepositoryPaths.TestCatalogPath).ReplaceLineEndings("\n");
        Assert.Equal(2, text.Split(original).Length);
        var broken = Catalog.Parse(text.Replace(original, changed));
        var differences = CatalogComparison.Differences(broken, TestCatalog.Instance);
        Assert.Contains(differences, difference => difference.StartsWith(expected, StringComparison.Ordinal));
    }
}
