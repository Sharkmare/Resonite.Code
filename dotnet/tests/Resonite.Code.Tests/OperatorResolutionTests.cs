using Resonite.Code.Catalogs;
using Resonite.Code.Checking;

namespace Resonite.Code.Tests;

// Each operator becomes the node the editor's overload search picks for its operands (NodeOverloadHelper.RankOverload):
// the expected nodes are the engine's, read from the decompile and the catalog generated from the install.
public sealed class OperatorResolutionTests
{
    private const string Source = """
        object Board as board {
          var Board/Count: int = 0
          var Board/Ratio: float = 0
          var Board/Open: bool = false
          var Board/Label: string = ""
          var Board/Offset: float3 = float3(0, 0, 0)
          slot Marker as marker {}
          graph Logic {
            runs HostUser()
            let scaled = $Board/Offset * 2
            let widened = $Board/Count + 2.5
            let counted = $Board/Count + 1
            let joined = $Board/Label + "!"
            let same = $Board/Ratio == $Board/Ratio
            let slots = @marker == @marker
            let closed = !$Board/Open
            let picked = $Board/Open ? $Board/Offset : float3(0, 1, 0)
            let less = $Board/Count < $Board/Ratio
            let negative = -$Board/Offset
            when ButtonEvents().Pressed {
              $Board/Ratio := widened
            }
          }
        }
        """;

    [Fact]
    public void OperatorsResolveToTheEngineNodes()
    {
        var result = Checker.Check(Source, Catalog.Load(RepositoryPaths.TestCatalogPath));
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        var byLine = result.Operators!.ToDictionary(
            pair => pair.Key.Position.Line,
            pair => $"{Catalog.KeyBaseName(pair.Value.Node.Name)}{(pair.Value.TypeArguments.Count == 0 ? "" : $"<{string.Join(",", pair.Value.TypeArguments)}>")} -> {pair.Value.ResultType}");

        Assert.Equal("Mul_Float3_Float -> float3", byLine[10]);
        Assert.Equal("ValueAdd<float> -> float", byLine[11]);
        Assert.Equal("ValueAdd<int> -> int", byLine[12]);
        Assert.Equal("ConcatenateString -> string", byLine[13]);
        Assert.Equal("ValueEquals<float> -> bool", byLine[14]);
        Assert.Equal("ObjectEquals<Slot> -> bool", byLine[15]);
        Assert.Equal("NOT_Bool -> bool", byLine[16]);
        Assert.Equal("ValueConditional<float3> -> float3", byLine[17]);
        Assert.Equal("ValueLessThan<float> -> bool", byLine[18]);
        Assert.Equal("ValueNegate<float3> -> float3", byLine[19]);
        Assert.Equal(10, byLine.Count);
    }
}
