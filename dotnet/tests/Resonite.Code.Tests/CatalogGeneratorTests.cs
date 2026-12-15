using System.Text.Json.Nodes;
using Resonite.Code.CatalogGenerator;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Xunit.Abstractions;

namespace Resonite.Code.Tests;

// Generates the catalog once from the Resonite install the tests find (RESONITE_PATH, else Steam's default).
// Without an install it holds null, and the tests that need one say so and pass; set
// RESONITE_CODE_REQUIRE_INSTALL=1 to make a missing install fail them instead.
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

    // The comparison can fail: a test catalog that disagrees with the engine in each way is caught.
    [Theory]
    [InlineData("\"type\": \"float3\"\n        },\n        \"UVScale\"", "\"type\": \"float2\"\n        },\n        \"UVScale\"", "component BoxMesh member Size")]
    [InlineData("FrooxEngine.BoxCollider\",\n      \"version\": 1,", "FrooxEngine.BoxCollider\",\n      \"version\": 2,", "component BoxCollider version")]
    [InlineData("\"OnTrue\",\n        \"OnFalse\"", "\"OnFalse\",\n        \"OnTrue\"", "node If impulseOutputs")]
    [InlineData("\"Trigger\",\n        \"StaticTrigger\",", "\"StaticTrigger\",\n        \"Trigger\",", "type ColliderType values")]
    [InlineData("\"OnUpdate\"\n      ],\n      \"fires\": {\n        \"by\": \"update\",\n        \"runner\": \"UpdatingUser\"\n      }\n    },\n    \"If\"", "\"OnUpdate\"\n      ],\n      \"fires\": {\n        \"by\": \"update\",\n        \"runner\": \"OnlyForUser\"\n      }\n    },\n    \"If\"", "node SecondsTimer fires")]
    [InlineData("\"T\": \"unmanaged\"\n      },\n      \"validTypes\": [\n        \"float\",\n        \"double\",\n        \"float2\",", "\"T\": \"unmanaged\"\n      },\n      \"validTypes\": [\n        \"bool\",\n        \"double\",\n        \"float2\",", "node ValueSmoothLerp<T> validTypes")]
    [InlineData("\"type\": \"ButtonEventHandler\",\n          \"signature\": \"(IButton,ButtonEventData)\"", "\"type\": \"ButtonEventHandler\",\n          \"signature\": \"(IButton)\"", "component TouchButton member Pressed")]
    [InlineData("\"keyType\": \"BodyNode\"", "\"keyType\": \"Slot\"", "component BipedRig member Bones")]
    [InlineData("\"Position\": {\n          \"kind\": \"field\",\n          \"type\": \"float\"\n        },\n        \"Value\": {\n          \"kind\": \"field\",\n          \"type\": \"T\"", "\"Position\": {\n          \"kind\": \"field\",\n          \"type\": \"double\"\n        },\n        \"Value\": {\n          \"kind\": \"field\",\n          \"type\": \"T\"", "syncObject ValueGradientDriver.Point<T> member Position")]
    public void ADisagreementIsReported(string original, string changed, string expected)
    {
        var text = File.ReadAllText(RepositoryPaths.TestCatalogPath).ReplaceLineEndings("\n");
        Assert.Equal(2, text.Split(original).Length);
        var broken = Catalog.Parse(text.Replace(original, changed));
        var differences = CatalogComparison.Differences(broken, TestCatalog.Instance);
        Assert.Contains(differences, difference => difference.StartsWith(expected, StringComparison.Ordinal));
    }
}
