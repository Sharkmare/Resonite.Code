using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Lowering;
using Resonite.Code.Scripting;
using TypeScript = Resonite.Code.TypeScript;

namespace Resonite.Code.Python.Tests;

internal static class Paths
{
    public static string Root { get; } = FindRoot();

    public static string Under(params string[] parts) => Path.Combine([Root, .. parts]);

    public static string CatalogPath => Under("fixtures", "catalog", "test-catalog.json");

    public static Catalog Catalog { get; } = Catalog.Load(CatalogPath);

    public static string Read(params string[] parts) => File.ReadAllText(Under(parts));

    public static TheoryData<string> Names(params string[] folder)
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.EnumerateFiles(Under(folder), "*.py").Order(StringComparer.Ordinal))
            data.Add(Path.GetFileNameWithoutExtension(path));
        return data;
    }

    public static List<JsonNode> Expected(params string[] parts) => [.. JsonNode.Parse(Read(parts))!["findings"]!.AsArray().Select(finding => finding!)];

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "spec", "LANGUAGE.md")))
                return directory.FullName;
        throw new InvalidOperationException("the tests run from inside the Resonite.Code repository");
    }
}

public sealed class TwinTests
{
    public static TheoryData<string> Twins() => Paths.Names("fixtures", "python", "twins");

    public static TheoryData<string> Examples() => Paths.Names("examples", "python");

    private static void AssertTheSameText(string python, string typeScript)
    {
        var ours = PythonCheck.Check(python, Paths.Catalog);
        var theirs = TypeScript.TypeScriptCheck.Check(typeScript, Paths.Catalog);
        Assert.True(ours.Transpiled.Succeeded, string.Join("\n", ours.Findings));
        Assert.Equal(theirs.Transpiled.Rcode, ours.Transpiled.Rcode);
        Assert.Equal(theirs.Findings.Select(finding => finding.Code).Order(StringComparer.Ordinal), ours.Findings.Select(finding => finding.Code).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Twins))]
    public void TheTwinGivesTheRcodeOfItsTypeScriptTwin(string name) =>
        AssertTheSameText(Paths.Read("fixtures", "python", "twins", name + ".py"), Paths.Read("fixtures", "typescript", "twins", name + ".ts"));

    [Theory]
    [MemberData(nameof(Twins))]
    public void TheTwinGivesItsFindingsAtThePythonLines(string name)
    {
        var result = PythonCheck.Check(Paths.Read("fixtures", "python", "twins", name + ".py"), Paths.Catalog);
        var expected = Paths.Expected("fixtures", "python", "twins", name + ".expected.json").Select(finding => $"{finding["code"]}@{finding["line"]}");
        Assert.Equal(expected.Order(StringComparer.Ordinal), result.Findings.Select(finding => $"{finding.Code}@{finding.Position.Line}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void TheExampleChecksCleanAndGivesTheRcodeOfTheTypeScriptOne(string name)
    {
        var source = Paths.Read("examples", "python", name + ".py");
        Assert.Empty(PythonCheck.Check(source, Paths.Catalog).Findings);
        AssertTheSameText(source, Paths.Read("examples", "typescript", name + ".ts"));
    }

    [Fact]
    public void EveryTypeScriptTwinAndExampleHasAPythonOne()
    {
        foreach (var (folder, python) in new[] { ("fixtures/typescript/twins", "fixtures/python/twins"), ("examples/typescript", "examples/python") })
        {
            foreach (var path in Directory.EnumerateFiles(Paths.Under(folder), "*.ts"))
                Assert.True(File.Exists(Paths.Under(python, Path.GetFileNameWithoutExtension(path) + ".py")), $"{path} has no Python twin");
        }
    }
}

public sealed class RefusalTests
{
    public static TheoryData<string> Refusals() => Paths.Names("fixtures", "python", "refusals");

    [Theory]
    [MemberData(nameof(Refusals))]
    public void TheFixtureIsRefusedWhereItSays(string name)
    {
        var result = Transpiler.Transpile(Paths.Read("fixtures", "python", "refusals", name + ".py"));
        Assert.Null(result.Rcode);
        var expected = Paths.Expected("fixtures", "python", "refusals", name + ".expected.json").Select(finding => $"{finding["code"]}@{finding["line"]}:{finding["column"]}");
        Assert.Equal(expected.Order(StringComparer.Ordinal),
            result.Findings.Select(finding => $"{finding.Code}@{finding.Position.Line}:{finding.Position.Column}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryRefusalCodeHasAFixture()
    {
        var covered = Directory.EnumerateFiles(Paths.Under("fixtures", "python", "refusals"), "*.expected.json")
            .SelectMany(path => Paths.Expected(path)).Select(finding => finding["code"]!.GetValue<string>()).ToHashSet();
        Assert.DoesNotContain(RefusalCodes.All, code => !covered.Contains(code));
    }
}

public sealed class SharedNodeTests
{
    private const string Python = """
        lamp = object("Lamp")
        shade = lamp.slot("Shade")
        with lamp.graph("Glow"):
            total = ValueAdd[float3](A=float3(1, 0, 0), B=float3(0, 1, 0))
            drive(lamp.Position, total)
            drive(shade.Position, ValueAdd[float3](A=total, B=total))
        """;

    private const string TypeScriptSource = """
        const lamp = object("Lamp");
        const shade = lamp.slot("Shade");
        lamp.graph("Glow", () => {
          let total = ValueAdd<float3>({ A: float3(1, 0, 0), B: float3(0, 1, 0) });
          drive(lamp.Position, total);
          drive(shade.Position, ValueAdd<float3>({ A: total, B: total }));
        });
        """;

    private static void AssertOneNodeFeedsBoth(string? rcode)
    {
        Assert.NotNull(rcode);
        var result = Checker.Check(rcode, Paths.Catalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings) + "\n" + rcode);
        var owner = Assert.Single(result.Objects);
        var graph = GraphLowering.Lower(owner.Root.Graphs.Single(), result, Paths.Catalog, owner);
        Assert.Equal(2, graph.Nodes.Count(node => node.Type == "ValueAdd<float3>"));
        Assert.Equal(2, graph.Reads.Count(read => read.Source == "total" && read.Target != "total" && read.TargetPort is "A" or "B"));
        Assert.Single(graph.Reads, read => read.Source == "total" && read.TargetPort == "Value");
    }

    [Fact]
    public void APythonNameOfANodeIsOneNode() => AssertOneNodeFeedsBoth(PythonCheck.Check(Python, Paths.Catalog).Transpiled.Rcode);

    [Fact]
    public void ATypeScriptNameOfANodeIsOneNode() => AssertOneNodeFeedsBoth(TypeScript.TypeScriptCheck.Check(TypeScriptSource, Paths.Catalog).Transpiled.Rcode);
}

public sealed class MeaningTests
{
    public static TheoryData<string> Fixtures() => Paths.Names("fixtures", "python", "meaning");

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void TheFixtureSaysWhereTheMeaningDiffers(string name)
    {
        var result = PythonCheck.Check(Paths.Read("fixtures", "python", "meaning", name + ".py"), Paths.Catalog);
        var expected = Paths.Expected("fixtures", "python", "meaning", name + ".expected.json")
            .Select(finding => $"{finding["severity"]} {finding["code"]}@{finding["line"]}:{finding["column"]}");
        Assert.Equal(expected.Order(StringComparer.Ordinal), result.Findings
            .Select(finding => $"{(finding.Severity == Severity.Error ? "error" : "warning")} {finding.Code}@{finding.Position.Line}:{finding.Position.Column}")
            .Order(StringComparer.Ordinal));
        var refused = result.Findings.Any(finding => !finding.FromChecker && finding.Severity == Severity.Error);
        Assert.Equal(refused, result.Transpiled.Rcode is null);
    }

    [Fact]
    public void TypeScriptWarnsOfWholeDivisionAndStillWritesTheText()
    {
        var result = TypeScript.TypeScriptCheck.Check(Paths.Read("fixtures", "typescript", "meaning", "whole_division.ts"), Paths.Catalog);
        Assert.NotNull(result.Transpiled.Rcode);
        var expected = Paths.Expected("fixtures", "typescript", "meaning", "whole_division.expected.json").Select(finding => $"{finding["code"]}@{finding["line"]}");
        Assert.Equal(expected.Order(StringComparer.Ordinal), result.Findings.Select(finding => $"{finding.Code}@{finding.Position.Line}").Order(StringComparer.Ordinal));
        Assert.All(result.Findings, finding => Assert.Equal(Severity.Warning, finding.Severity));
    }
}

public sealed class CommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("resonite-code-python").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private (int Exit, bool Written) Transpile(string source)
    {
        var file = Path.Combine(_folder, "script.py");
        File.WriteAllText(file, source);
        var exit = Cli.Program.Run(["transpile", file, "--catalog", Paths.CatalogPath], TextWriter.Null, TextWriter.Null);
        return (exit, File.Exists(Path.ChangeExtension(file, ".rcode")));
    }

    [Fact]
    public void APythonFileIsWrittenAsResoniteCode() =>
        Assert.Equal((0, true), Transpile(Paths.Read("examples", "python", "sliding_door.py")));

    [Fact]
    public void WrittenTextThatDoesNotParseIsAFindingAtItsSourceLine()
    {
        const string Source = "thing = object(\"Thing\")\nthing.add(slot)\n";
        var finding = Assert.Single(PythonCheck.Check(Source, Paths.Catalog).Findings);
        Assert.Equal(("syntax", 2), (finding.Code, finding.Position.Line));
    }

    [Theory]
    [InlineData("via(If(Condition=True), \"R}un\")", "via(If(Condition=c), \"Run\")", 33)]
    [InlineData("fire(wait, \"let\")", "fire(wait, \"Run\")", 20)]
    public void ABadOperationNameIsRefusedWhereItStands(string step, string usage, int column)
    {
        var source = $"with graph(\"Loose\"):\n    with when(ButtonEvents().Pressed):\n        {step}\n";
        var finding = Assert.Single(PythonCheck.Check(source, Paths.Catalog).Findings);
        Assert.Equal((3, column), (finding.Position.Line, finding.Position.Column));
        Assert.Contains(usage, finding.Message);
    }

    [Fact]
    public void AWhenBlockOutsideAGraphIsRefused() =>
        Assert.False(Transpiler.Transpile("with when(a):\n    x = Foo()\n").Succeeded);

    [Fact]
    public void ASlotWithoutANameIsExplainedInPython()
    {
        var finding = Assert.Single(Transpiler.Transpile("thing = object(\"Thing\")\nthing.slot()\n").Findings);
        Assert.Contains("Position=...", finding.Message);
    }

    [Fact]
    public void AnOctalEscapeIsOneCharacter() =>
        Assert.Contains("\"A B\"", Transpiler.Transpile("thing = object(\"\\101 \\102\")\n").Rcode);

    [Fact]
    public void AChangedMeaningWritesNothing() =>
        Assert.Equal((1, false), Transpile(Paths.Read("fixtures", "python", "meaning", "whole_division.py")));
}
