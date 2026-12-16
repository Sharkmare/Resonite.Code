using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;

namespace Resonite.Code.Tests;

public sealed class ConformanceFixtureTests
{
    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.EnumerateFiles(RepositoryPaths.CheckFixtures, "*.rcode").Order(StringComparer.Ordinal))
            data.Add(Path.GetFileNameWithoutExtension(path));
        return data;
    }

    [Fact]
    public void EveryFindingCodeHasAFixture()
    {
        var expectedCodes = Directory.EnumerateFiles(RepositoryPaths.CheckFixtures, "*.expected.json")
            .SelectMany(path => Expected(path).Select(finding => finding.Code))
            .ToHashSet();
        var allCodes = typeof(FindingCodes).GetFields().Select(field => (string)field.GetValue(null)!);
        var untested = allCodes.Where(code => !expectedCodes.Contains(code)).ToList();
        Assert.True(untested.Count == 0, "no fixture expects: " + string.Join(", ", untested));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void FixtureGivesItsExpectedFindings(string name)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.CheckFixtures, name + ".rcode"));
        var expected = Expected(Path.Combine(RepositoryPaths.CheckFixtures, name + ".expected.json"))
            .Select(finding => $"{finding.Code}@{finding.Line}").Order(StringComparer.Ordinal).ToList();
        var result = Checker.Check(source, TestCatalog.Instance, uiVocabulary: UiVocabularyFile.Instance);
        var actual = result.Findings.Select(finding => $"{finding.Code}@{finding.Position.Line}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ExamplesCheckClean()
    {
        var examples = Directory.EnumerateFiles(RepositoryPaths.Examples, "*.rcode").ToList();
        Assert.NotEmpty(examples);
        foreach (var path in examples)
        {
            var result = Checker.Check(File.ReadAllText(path), TestCatalog.Instance);
            Assert.True(result.Findings.Count == 0, $"{path}: {string.Join("; ", result.Findings)}");
        }
    }

    [Fact]
    public void AWrongKindIsAnErrorAndAnObjectFormOfAValueAWarningEachNamingItsTwin()
    {
        var result = Checker.Check(File.ReadAllText(Path.Combine(RepositoryPaths.CheckFixtures, "type_argument.rcode")), TestCatalog.Instance);
        Assert.Equal(
            [
                "4 Error close: ValueField<int>",
                "5 Error close: ReferenceField<Slot>",
                "10 Error close: ObjectEquals<Slot>",
                "11 Warning close: ValueEquals<int>",
            ],
            result.Findings.Select(finding => $"{finding.Position.Line} {finding.Severity} {finding.Message[(finding.Message.IndexOf("close:", StringComparison.Ordinal))..]}"));
    }

    private static IEnumerable<(string Code, int Line)> Expected(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        return root["findings"]!.AsArray().Select(item => (item!["code"]!.GetValue<string>(), item["line"]!.GetValue<int>()));
    }
}

internal static class RepositoryPaths
{
    public static string Root { get; } = FindRoot();

    public static string CheckFixtures => Path.Combine(Root, "fixtures", "check");

    public static string Examples => Path.Combine(Root, "examples");

    public static string TestCatalogPath => Path.Combine(Root, "fixtures", "catalog", "test-catalog.json");

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "spec", "LANGUAGE.md")))
                return directory.FullName;
        throw new InvalidOperationException("the tests run from inside the Resonite.Code repository");
    }
}

internal static class UiVocabularyFile
{
    public static string Path { get; } = System.IO.Path.Combine(RepositoryPaths.Root, "fixtures", "ui", "uix-vocabulary.json");

    public static Resonite.Code.Ui.UiVocabulary Instance { get; } = Resonite.Code.Ui.UiVocabulary.Load(Path);
}

internal static class TestCatalog
{
    public static Catalog Instance { get; } = Catalog.Load(RepositoryPaths.TestCatalogPath);
}
