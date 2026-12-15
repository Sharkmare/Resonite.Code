using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;

namespace Resonite.Code.TypeScript.Tests;

internal static class Paths
{
    public static string Root { get; } = FindRoot();

    public static string Examples => Path.Combine(Root, "examples");

    public static string TypeScriptExamples => Path.Combine(Root, "examples", "typescript");

    public static string CheckFixtures => Path.Combine(Root, "fixtures", "check");

    public static string Twins => Path.Combine(Root, "fixtures", "typescript", "twins");

    public static string Refusals => Path.Combine(Root, "fixtures", "typescript", "refusals");

    public static string TestCatalogPath => Path.Combine(Root, "fixtures", "catalog", "test-catalog.json");

    public static Catalog TestCatalog { get; } = Catalog.Load(TestCatalogPath);

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "spec", "LANGUAGE.md")))
                return directory.FullName;
        throw new InvalidOperationException("the tests run from inside the Resonite.Code repository");
    }

    public static List<(string Code, int Line, int? Column)> Expected(string path) =>
        JsonNode.Parse(File.ReadAllText(path))!["findings"]!.AsArray()
            .Select(item => (item!["code"]!.GetValue<string>(), item["line"]!.GetValue<int>(), item["column"]?.GetValue<int>()))
            .ToList();
}

// Every example has a TypeScript twin, and the twin builds the same object: the same slots, components, members and ids,
// and every graph lowered to the same engine nodes and wires.
public sealed class ExampleTwinTests
{
    public static TheoryData<string> Examples()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.EnumerateFiles(Paths.Examples, "*.rcode").Order(StringComparer.Ordinal))
            data.Add(Path.GetFileNameWithoutExtension(path));
        return data;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void TheTwinChecksCleanAndBuildsWhatTheExampleBuilds(string name)
    {
        var twinPath = Path.Combine(Paths.TypeScriptExamples, name + ".ts");
        Assert.True(File.Exists(twinPath), $"examples/{name}.rcode has no TypeScript twin at examples/typescript/{name}.ts");

        var result = TypeScriptCheck.Check(File.ReadAllText(twinPath), Paths.TestCatalog);
        Assert.True(result.Findings.Count == 0, string.Join("\n", result.Findings));

        var original = Checker.Check(File.ReadAllText(Path.Combine(Paths.Examples, name + ".rcode")), Paths.TestCatalog);
        Assert.Empty(original.Findings);
        var built = Canonical.Build(original, Paths.TestCatalog);
        Assert.DoesNotContain("not lowered", built);
        Assert.Equal(built, Canonical.Build(result.Check!, Paths.TestCatalog));
    }

    [Fact]
    public void EveryTypeScriptExampleIsATwin()
    {
        foreach (var path in Directory.EnumerateFiles(Paths.TypeScriptExamples, "*.ts"))
            Assert.True(File.Exists(Path.Combine(Paths.Examples, Path.GetFileNameWithoutExtension(path) + ".rcode")), $"{path} twins no example");
    }

    // The comparison can fail: a twin that sets one member differently does not build what the example builds.
    [Fact]
    public void ATwinThatDiffersInOneValueBuildsSomethingElse()
    {
        var twin = File.ReadAllText(Path.Combine(Paths.TypeScriptExamples, "sliding_door.ts")).Replace("Speed: 6", "Speed: 7", StringComparison.Ordinal);
        var result = TypeScriptCheck.Check(twin, Paths.TestCatalog);
        Assert.Empty(result.Findings);
        var original = Checker.Check(File.ReadAllText(Path.Combine(Paths.Examples, "sliding_door.rcode")), Paths.TestCatalog);
        var built = Canonical.Build(original, Paths.TestCatalog);
        Assert.Contains("ValueFieldDrive<float3>", built);
        Assert.NotEqual(built, Canonical.Build(result.Check!, Paths.TestCatalog));
    }
}

// TypeScript twins of the checker's conformance fixtures: each gives the findings the .rcode fixture expects, at the
// TypeScript line of the statement they come from.
public sealed class FixtureTwinTests
{
    // TypeScript has no '@' to mark a reference, so a misspelt id is read as an enum name: the checker says the
    // member wants a reference (member-kind) where the .rcode fixture names an undefined id (undefined-reference).
    private static readonly Dictionary<string, string> CodesDifferByDesign = new(StringComparer.Ordinal)
    {
        ["undefined_reference"] = "an unbound identifier is an enum name in TypeScript",
    };

    public static TheoryData<string> Twins()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.EnumerateFiles(Paths.Twins, "*.ts").Order(StringComparer.Ordinal))
            data.Add(Path.GetFileNameWithoutExtension(path));
        return data;
    }

    [Theory]
    [MemberData(nameof(Twins))]
    public void TheTwinGivesItsFindingsAtTheTypeScriptLines(string name)
    {
        var result = TypeScriptCheck.Check(File.ReadAllText(Path.Combine(Paths.Twins, name + ".ts")), Paths.TestCatalog);
        Assert.True(result.Transpiled.Succeeded, string.Join("\n", result.Findings));
        var actual = result.Findings.Select(finding => $"{finding.Code}@{finding.Position.Line}").Order(StringComparer.Ordinal).ToList();
        var expected = Paths.Expected(Path.Combine(Paths.Twins, name + ".expected.json"))
            .Select(finding => $"{finding.Code}@{finding.Line}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(Twins))]
    public void TheTwinGivesTheCodesOfTheRcodeFixture(string name)
    {
        var fixture = Path.Combine(Paths.CheckFixtures, name + ".rcode");
        Assert.True(File.Exists(fixture), $"the twin {name}.ts has no fixture {name}.rcode");
        if (CodesDifferByDesign.ContainsKey(name))
            return;
        var result = TypeScriptCheck.Check(File.ReadAllText(Path.Combine(Paths.Twins, name + ".ts")), Paths.TestCatalog);
        var twinCodes = result.Findings.Select(finding => finding.Code).Order(StringComparer.Ordinal).ToList();
        var fixtureCodes = Paths.Expected(Path.Combine(Paths.CheckFixtures, name + ".expected.json")).Select(finding => finding.Code).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(fixtureCodes, twinCodes);

        if (fixtureCodes.Count == 0)
        {
            var original = Checker.Check(File.ReadAllText(fixture), Paths.TestCatalog);
            Assert.Equal(Canonical.Build(original, Paths.TestCatalog), Canonical.Build(result.Check!, Paths.TestCatalog));
        }
    }

    [Fact]
    public void TheTwinsCoverEveryFindingCodeOfAGraphOrObject()
    {
        // Left out: a syntax error of Resonite Code, which the transpiler never writes, and duplicate-id, whose fixture
        // gives one id to two elements: a TypeScript file refuses a const declared twice before the checker sees it.
        var unreachable = new HashSet<string>(StringComparer.Ordinal) { FindingCodes.Syntax, FindingCodes.DuplicateId };
        var covered = Directory.EnumerateFiles(Paths.Twins, "*.expected.json").SelectMany(path => Paths.Expected(path)).Select(finding => finding.Code).ToHashSet();
        var all = typeof(FindingCodes).GetFields().Select(field => (string)field.GetValue(null)!).Where(code => !unreachable.Contains(code));
        var uncovered = all.Where(code => !covered.Contains(code)).ToList();
        Assert.True(uncovered.Count == 0, "no twin gives: " + string.Join(", ", uncovered));
    }
}

public sealed class RefusalFixtureTests
{
    public static TheoryData<string> Refusals()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.EnumerateFiles(Paths.Refusals, "*.ts").Order(StringComparer.Ordinal))
            data.Add(Path.GetFileNameWithoutExtension(path));
        return data;
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void TheFixtureIsRefusedWhereItSays(string name)
    {
        var result = Transpiler.Transpile(File.ReadAllText(Path.Combine(Paths.Refusals, name + ".ts")));
        Assert.False(result.Succeeded);
        Assert.Null(result.Rcode);
        var actual = result.Findings.Select(finding => $"{finding.Code}@{finding.Position.Line}:{finding.Position.Column}").Order(StringComparer.Ordinal).ToList();
        var expected = Paths.Expected(Path.Combine(Paths.Refusals, name + ".expected.json"))
            .Select(finding => $"{finding.Code}@{finding.Line}:{finding.Column}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void EveryRefusalCodeHasAFixture()
    {
        var covered = Directory.EnumerateFiles(Paths.Refusals, "*.expected.json").SelectMany(path => Paths.Expected(path)).Select(finding => finding.Code).ToHashSet();
        var uncovered = RefusalCodes.All.Where(code => !covered.Contains(code)).ToList();
        Assert.True(uncovered.Count == 0, "no refusal fixture gives: " + string.Join(", ", uncovered));
        var declared = typeof(RefusalCodes).GetFields().Where(field => field.IsLiteral).Select(field => (string)field.GetValue(null)!).ToHashSet();
        Assert.Equal(declared.Order(), RefusalCodes.All.Order());
    }
}
