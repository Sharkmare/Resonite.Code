using System.Text.Json.Nodes;
using Resonite.Code.Cli;

namespace Resonite.Code.TypeScript.Tests;

public sealed class CliTests
{
    private static (int Exit, string Output) Run(params string[] arguments)
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        var exit = Program.Run(arguments, output, errors);
        return (exit, output + errors.ToString());
    }

    [Fact]
    public void TranspileWritesTheTextAndChecksIt()
    {
        var outPath = Path.Combine(Path.GetTempPath(), $"sliding_door_{Guid.NewGuid():N}.rcode");
        try
        {
            var (exit, output) = Run("transpile", Path.Combine(Paths.TypeScriptExamples, "sliding_door.ts"), "--catalog", Paths.TestCatalogPath, "--out", outPath);
            Assert.Equal(Program.Clean, exit);
            Assert.Contains("0 error(s)", output);
            Assert.Contains("drive @panel.Position = ValueSmoothLerp<float3>(", File.ReadAllText(outPath));
        }
        finally
        {
            File.Delete(outPath);
        }
    }

    [Fact]
    public void ARefusedFileWritesNothingAndExitsWithErrors()
    {
        var outPath = Path.Combine(Path.GetTempPath(), $"refused_{Guid.NewGuid():N}.rcode");
        var (exit, output) = Run("transpile", Path.Combine(Paths.Refusals, "exception.ts"), "--catalog", Paths.TestCatalogPath, "--out", outPath, "--json");
        Assert.Equal(Program.FoundErrors, exit);
        Assert.False(File.Exists(outPath));
        var report = JsonNode.Parse(output)!;
        Assert.Null(report["rcode"]);
        Assert.All(report["findings"]!.AsArray(), finding => Assert.Equal("transpile", finding!["from"]!.GetValue<string>()));
        Assert.Equal(2, report["findings"]!.AsArray().Count);
    }

    [Fact]
    public void CheckerFindingsComeBackAtTypeScriptLines()
    {
        var outPath = Path.Combine(Path.GetTempPath(), $"twin_{Guid.NewGuid():N}.rcode");
        try
        {
            var (exit, output) = Run("transpile", Path.Combine(Paths.Twins, "type_mismatch.ts"), "--catalog", Paths.TestCatalogPath, "--out", outPath);
            Assert.Equal(Program.FoundErrors, exit);
            Assert.Contains("type_mismatch.ts:10:", output);
        }
        finally
        {
            File.Delete(outPath);
        }
    }

    [Fact]
    public void TranspileWithoutACatalogIsMisuse()
    {
        var previous = Environment.GetEnvironmentVariable(Program.CatalogVariable);
        Environment.SetEnvironmentVariable(Program.CatalogVariable, null);
        try
        {
            Assert.Equal(Program.Misuse, Run("transpile", Path.Combine(Paths.TypeScriptExamples, "sliding_door.ts")).Exit);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Program.CatalogVariable, previous);
        }
    }
}
