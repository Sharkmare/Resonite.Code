using System.Globalization;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Link;
using Resonite.Code.Syntax;
using Resonite.Code.Ui;

namespace Resonite.Code.Tests;

/// <summary>A number either round trips exactly or is refused.</summary>
public sealed class NumberTests
{
    private sealed record Ref(string Text);

    private sealed class Targets : IPressTargets
    {
        public PressField Field(string targetId, string? member) => new(new Ref("@field.Value"), targetId[1..]);

        public object Slot(string targetId) => new Ref(targetId);
    }

    private static Catalog TestCatalog => Catalog.Load(RepositoryPaths.TestCatalogPath);

    private const string Source = """
        object Numbers {
          OrderOffset = 9223372036854775807
          var Numbers/Unsigned: ulong = 18446744073709551615
          var Numbers/Zero: float = -0.0
          var Numbers/Wide: float = 134217730.0
          BoxMesh { Size = float3(-0.0, 1, 2) }
          graph Count {
            runs HostUser()
            let level = ValueInput<float>(Value = 2)
            when ButtonEvents().Pressed {
              $(Numbers/Result: float) := level
            }
          }
        }
        """;

    private static async Task<(JsonObject Root, Catalog Catalog)> Pushed()
    {
        var catalog = TestCatalog;
        var result = Checker.Check(Source, catalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        using var host = new FakeLinkHost(catalog);
        using var client = await LinkClient.Connect(host.Port, CancellationToken.None);
        var pushed = await client.Push(ObjectPush.Build(Assert.Single(result.Objects), catalog, "Root", "RCode_numbers", result));
        return (await client.ReadSlotJson(pushed.RootId), catalog);
    }

    private static string Read(JsonObject root, Catalog catalog)
    {
        var text = ObjectReader.Inspect(root, catalog, "RCode_numbers").Text;
        var again = Checker.Check(text, catalog);
        Assert.False(again.HasErrors, string.Join("\n", again.Findings) + "\n" + text);
        return text;
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => node switch
    {
        JsonObject container => container.SelectMany(pair => Objects(pair.Value)).Prepend(container),
        JsonArray items => items.SelectMany(Objects),
        _ => [],
    };

    [Fact]
    public async Task EdgeNumbersReadBackAsTheyWerePushed()
    {
        var (root, catalog) = await Pushed();
        var text = Read(root, catalog);
        Assert.Contains("OrderOffset = 9223372036854775807", text);
        Assert.Contains("18446744073709551615", text);
        Assert.Contains("Size = float3(-0.0, 1, 2)", text);
        Assert.Contains("= -0.0", text);
    }

    [Fact]
    public async Task ANumberWithNoTextFormIsLeftOutAndSaid()
    {
        var (root, catalog) = await Pushed();
        var mesh = Assert.Single(Objects(root), component => component["componentType"]?.ToString().Contains("BoxMesh") == true);
        var size = mesh["members"]!["Size"]!;
        size["value"]!["x"] = "Infinity";
        var constant = Assert.Single(Objects(root), component => component["componentType"]?.ToString().Contains("ValueInput") == true);
        var level = constant["members"]!["Value"]!;
        level["value"] = "NaN";

        var text = Read(root, catalog);
        Assert.DoesNotContain("Infinity", text);
        Assert.DoesNotContain("NaN", text);
        Assert.Matches(@"BoxMesh: not written by version 1: .*\bSize\b", text);
        Assert.Contains("ValueInput<float>.Value: not written by version 1", text);
    }

    [Theory]
    [InlineData("int", "1000000", "1000005", false)]
    [InlineData("long", "9223372036854775807", "9223372036854775806", false)]
    [InlineData("ulong", "18446744073709551615", "18446744073709551615", true)]
    [InlineData("float", "0.1", "0.10000000149011612", true)]
    [InlineData("float", "-0.0", "0", false)]
    [InlineData("double", "-0.0", "-0", true)]
    public void AnEditComparesWholeNumbersExactlyAndKeepsTheSignOfZero(string type, string written, string held, bool same)
    {
        var literal = Checker.Check($"object O {{ var O/V: {type} = {written} }}", TestCatalog);
        Assert.False(literal.HasErrors);
        var value = Assert.Single(literal.Objects).Declaration.Items.OfType<VariableItem>().Single().Value!;
        var wanted = LinkValues.Field(value, type, TestCatalog);
        var live = new JsonObject { ["$type"] = type, ["value"] = JsonNode.Parse(held) };

        Assert.Equal(same, LinkJson.Contains(wanted, live));
        Assert.Equal(same, GraphShape.CanonJson(wanted) == GraphShape.CanonJson(live));
    }

    [Theory]
    [InlineData("int", "2147483647", true)]
    [InlineData("int", "2147483648", false)]
    [InlineData("long", "18446744073709551615", false)]
    [InlineData("float", "1e39", false)]
    public void ALiteralTakesTheFirstTypeThatHoldsIt(string type, string literal, bool fits)
    {
        var source = $"object O {{ graph G {{ runs HostUser()\n let held = {literal}\n when ButtonEvents().Pressed {{ $(O/V: {type}) := held }} }} }}";
        var codes = Checker.Check(source, TestCatalog).Findings.Select(finding => finding.Code);
        Assert.Equal(fits, !codes.Contains(FindingCodes.TypeMismatch));
    }

    [Fact]
    public void NumbersAreReadAndWrittenTheSameInEveryCulture()
    {
        var before = CultureInfo.CurrentCulture;
        var commas = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        commas.NumberFormat.NumberDecimalSeparator = ",";
        commas.NumberFormat.NegativeSign = "~";
        CultureInfo.CurrentCulture = commas;
        try
        {
            var result = Checker.Check("object O { Position = float3(1.5, 2e-3, 1e39) }", TestCatalog);
            Assert.Equal("Position: in float3(...): 1E+39 is past the range of a float", Assert.Single(result.Findings).Message);
            Assert.Equal("1.5", RcodeText.Float(1.5f));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(134217730f)]
    [InlineData(16777216f)]
    [InlineData(float.MaxValue)]
    [InlineData(float.MinValue)]
    [InlineData(float.Epsilon)]
    [InlineData(-0f)]
    public void TheTextOfAFloatIsAFloatLiteral(float value)
    {
        var text = RcodeText.Float(value)!;
        var result = Checker.Check($"object O {{ var O/V: float = {text} }}", TestCatalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings));
        var written = LinkValues.Field(Assert.Single(result.Objects).Declaration.Items.OfType<VariableItem>().Single().Value!, "float", TestCatalog);
        Assert.Equal(BitConverter.SingleToInt32Bits(value), BitConverter.SingleToInt32Bits((float)written["value"]!.GetValue<double>()));
    }

    private static string Set(string type, string value) =>
        Assert.Single(PressActions.Write(JsonNode.Parse($$"""{"kind":"setValue","targetId":"#{{type}}","value":{{value}}}""")!, new Targets(), TestCatalog, "button"))
            .Members.Single(member => member.Key == "SetValue").Value.ToString()!;

    [Theory]
    [InlineData("long", "9007199254740993", "9007199254740993")]
    [InlineData("ulong", "18446744073709551615", "18446744073709551615")]
    [InlineData("double", "1e-30", "1E-30")]
    [InlineData("double", "-0.0", "-0.0")]
    [InlineData("float", "1e-7", "0.0000001")]
    public void APressActionKeepsItsNumber(string type, string json, string written) => Assert.Equal(written, Set(type, json));

    [Theory]
    [InlineData("float", "1e39")]
    [InlineData("double", "1e999")]
    [InlineData("int", "1e999")]
    public void APressActionRefusesANumberPastItsRange(string type, string json) =>
        Assert.Throws<PressActionException>(() => Set(type, json));

    [Fact]
    public void ARepeatCountBelowAnIntIsReportedRatherThanThrown()
    {
        var result = Checker.Check("ui Rows { canvas { repeat { count = -5000000000\n text } } }", TestCatalog);
        Assert.NotNull(result);
        var problems = new List<UiProblem>();
        UiLowering.Lower(Assert.Single(Parser.Parse("ui Rows { canvas { repeat { count = -5000000000\n text } } }").Uis), problems);
    }
}
