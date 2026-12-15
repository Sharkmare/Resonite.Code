using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Cli;

namespace Resonite.Code.Tests;

public sealed class CatalogTests
{
    [Theory]
    [InlineData("""{"format": "something-else", "formatVersion": 1}""")]
    [InlineData("""{"format": "resonite-code-catalog", "formatVersion": 2}""")]
    [InlineData("""{"format": "resonite-code-catalog", "formatVersion": 1, "components": {"ValueField<T>": {"encoded": "x", "members": {}}}}""")]
    [InlineData("""{"format": "resonite-code-catalog", "formatVersion": 1, "components": {"A": {"encoded": "x", "members": {"B": {"kind": "field"}}}}}""")]
    [InlineData("""{"format": "resonite-code-catalog", "formatVersion": 1, "types": {"x": {"kind": "struct", "encoded": "x"}}}""")]
    [InlineData("not json")]
    public void MalformedCatalogsAreRefused(string json) => Assert.Throws<CatalogException>(() => Catalog.Parse(json));

    [Fact]
    public void TypeParametersAreSubstitutedAsWholeWords()
    {
        Assert.Equal("IField<float3>", TypeText.Substitute("IField<T>", ["T"], ["float3"]));
        Assert.Equal("Thing<float3,TValue>", TypeText.Substitute("Thing<T,TValue>", ["T"], ["float3"]));
    }

    [Fact]
    public void BoundComponentsMergeTheBaseMembersAndBindTheirParameters()
    {
        var definition = TestCatalog.Instance.FindComponent("ValueCopy", 1)!;
        var bound = new BoundComponent(definition, [new Syntax.TypeName("float3", [], false, default)]);
        Assert.Equal("ValueCopy<float3>", bound.DisplayName);
        Assert.Equal("IField<float3>", bound.Member("Source")!.Target);
        Assert.Equal(MemberKind.Field, bound.Member("Enabled")!.Kind);
        Assert.Null(TestCatalog.Instance.FindComponent("ValueCopy", 0));
    }
}

public sealed class CliTests
{
    [Fact]
    public void CheckExitsZeroOnACleanFileOneOnErrorsAndTwoOnMisuse()
    {
        var catalog = RepositoryPaths.TestCatalogPath;
        var clean = Path.Combine(RepositoryPaths.Examples, "sliding_door.rcode");
        var broken = Path.Combine(RepositoryPaths.CheckFixtures, "unknown_member.rcode");
        Assert.Equal(Program.Clean, Run(["check", clean, "--catalog", catalog], out _));
        Assert.Equal(Program.FoundErrors, Run(["check", broken, "--catalog", catalog], out var report));
        Assert.Contains("unknown-member", report);
        Assert.Equal(Program.Misuse, Run(["check", clean], out _, catalogVariable: ""));
        Assert.Equal(Program.Misuse, Run(["check", "--catalog", catalog], out _));
        Assert.Equal(Program.Misuse, Run(["check", Path.Combine(RepositoryPaths.Root, "missing.rcode"), "--catalog", catalog], out _));
        Assert.Equal(Program.Misuse, Run(["frobnicate"], out _));
    }

    [Fact]
    public void CheckWritesJsonFindings()
    {
        var broken = Path.Combine(RepositoryPaths.CheckFixtures, "value_shape.rcode");
        Run(["check", broken, "--catalog", RepositoryPaths.TestCatalogPath, "--json"], out var report);
        var root = System.Text.Json.Nodes.JsonNode.Parse(report)!.AsArray();
        Assert.Equal(4, root[0]!["findings"]!.AsArray().Count);
    }

    [Fact]
    public void ModuleFilesLendTheirModules()
    {
        var directory = Directory.CreateTempSubdirectory("resonite-code-cli-");
        try
        {
            var library = Path.Combine(directory.FullName, "library.rcode");
            var user = Path.Combine(directory.FullName, "user.rcode");
            File.WriteAllText(library, "module Half {\n  in value: float\n  out half: float = value / 2\n}\n");
            File.WriteAllText(user, "graph G {\n  let x = Half(value = 4).half\n}\n");
            Assert.Equal(Program.FoundErrors, Run(["check", user, "--catalog", RepositoryPaths.TestCatalogPath], out _));
            Assert.Equal(Program.Clean, Run(["check", user, "--catalog", RepositoryPaths.TestCatalogPath, "--modules", library], out _));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ParseReportsTheSyntaxError()
    {
        Assert.Equal(Program.FoundErrors, Run(["parse", Path.Combine(RepositoryPaths.CheckFixtures, "syntax.rcode")], out var report));
        Assert.Contains("syntax", report);
        Assert.Equal(Program.Clean, Run(["parse", Path.Combine(RepositoryPaths.Examples, "sliding_door.rcode")], out _));
    }

    private static int Run(string[] arguments, out string output, string? catalogVariable = null)
    {
        var previous = Environment.GetEnvironmentVariable(Program.CatalogVariable);
        if (catalogVariable is not null)
            Environment.SetEnvironmentVariable(Program.CatalogVariable, catalogVariable.Length == 0 ? null : catalogVariable);
        try
        {
            using var writer = new StringWriter();
            using var errors = new StringWriter();
            var code = Program.Run(arguments, writer, errors);
            output = writer + errors.ToString();
            return code;
        }
        finally
        {
            Environment.SetEnvironmentVariable(Program.CatalogVariable, previous);
        }
    }
}
