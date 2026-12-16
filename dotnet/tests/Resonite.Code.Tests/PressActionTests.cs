using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Ui;

namespace Resonite.Code.Tests;

/// <summary>Press actions write the components the engine's UIX builder attaches.</summary>
public sealed class PressActionTests
{
    private sealed record Ref(string Text);

    private sealed class Targets : IPressTargets
    {
        private readonly Dictionary<string, (string Reference, string Type)> _fields = new(StringComparer.Ordinal)
        {
            ["#flag"] = ("@flag.Value", "bool"),
            ["#index"] = ("@chosen.Value", "int"),
            ["#tint"] = ("@tint.Value", "colorX"),
            ["#mode"] = ("@mode.Value", "ColliderType"),
            ["#name"] = ("@name.Value", "string"),
        };

        public PressField Field(string targetId, string? member) =>
            _fields.TryGetValue(targetId, out var field)
                ? new PressField(new Ref(field.Reference), field.Type)
                : throw new PressActionException($"no element '{targetId}' built");

        public object Slot(string targetId) => targetId == "#target" ? new Ref("@target") : throw new PressActionException($"no slot '{targetId}'");
    }

    private static Catalog TestCatalog => Catalog.Load(RepositoryPaths.TestCatalogPath);

    private static string Text(PressComponent component) =>
        $"{component.Type} {{ {string.Join("; ", component.Members.Select(member => $"{member.Key} = {(member.Value is Ref reference ? reference.Text : member.Value)}"))} }}";

    private static string Write(string actionJson) =>
        string.Join("\n", PressActions.Write(JsonNode.Parse(actionJson)!, new Targets(), TestCatalog, "button").Select(Text));

    [Theory]
    [InlineData("""{"kind":"toggleField","targetId":"#flag"}""", "ButtonToggle { TargetValue = @flag.Value }")]
    [InlineData("""{"kind":"setValue","targetId":"#index","value":2}""", "ButtonValueSet<int> { TargetValue = @chosen.Value; SetValue = 2 }")]
    [InlineData("""{"kind":"setValue","targetId":"#name","value":"a \"b\""}""", """ButtonValueSet<string> { TargetValue = @name.Value; SetValue = "a \"b\"" }""")]
    [InlineData("""{"kind":"setValue","targetId":"#mode","value":"trigger"}""", "ButtonValueSet<ColliderType> { TargetValue = @mode.Value; SetValue = Trigger }")]
    [InlineData("""{"kind":"setValue","targetId":"#tint","value":"#ff8000"}""", "ButtonValueSet<colorX> { TargetValue = @tint.Value; SetValue = colorX(1, 0.5019608, 0, 1, sRGB) }")]
    [InlineData("""{"kind":"cycleValue","targetId":"#index","values":[0,1,2]}""", "ButtonValueCycle<int> { TargetValue = @chosen.Value; Values = [0, 1, 2] }")]
    [InlineData("""{"kind":"editColor","targetId":"#tint","alpha":true,"continuous":false}""", "ButtonEditColorX { Target = @tint.Value; Alpha = true; Continuous = false }")]
    [InlineData("""{"kind":"dynamicImpulse","tag":"Open","releasedTag":"Close","excludeDisabled":true,"target":"#target"}""",
        """ButtonDynamicImpulseTrigger { PressedTag = "Open"; ReleasedTag = "Close"; ExcludeDisabled = true; Target = @target }""")]
    public void EachKindWritesItsComponent(string action, string expected) => Assert.Equal(expected, Write(action));

    [Fact]
    public void AnArrayWritesOneComponentPerAction() =>
        Assert.Equal(["ButtonToggle { TargetValue = @flag.Value }", """ButtonDynamicImpulseTrigger { PressedTag = "Go" }"""],
            Write("""[{"kind":"toggleField","targetId":"#flag"},{"kind":"dynamicImpulse","tag":"Go"}]""").Split('\n'));

    [Theory]
    [InlineData("""{"kind":"toggleField","targetId":"#index"}""", "needs a bool field")]
    [InlineData("""{"kind":"editColor","targetId":"#flag"}""", "needs a colorX field")]
    [InlineData("""{"kind":"dynamicImpulse"}""", "needs 'tag'")]
    [InlineData("""{"kind":"cycleValue","targetId":"#index","values":[]}""", "non-empty 'values'")]
    [InlineData("""{"kind":"setValue","targetId":"#index"}""", "needs 'value'")]
    [InlineData("""{"kind":"setValue","targetId":"#index","value":1.5}""", "whole number")]
    [InlineData("""{"kind":"setValue","targetId":"#mode","value":"Sideways"}""", "is not a value of ColliderType")]
    [InlineData("""{"kind":"setValue","targetId":"#index","value":1,"extra":1}""", "unknown key 'extra'")]
    [InlineData("""{"kind":"spin"}""", "unknown kind 'spin'")]
    [InlineData("""{"kind":"toggleField","targetId":"#missing"}""", "no element '#missing'")]
    public void ARefusedActionSaysWhy(string action, string reason)
    {
        var failure = Assert.Throws<PressActionException>(() => Write(action));
        Assert.Contains(reason, failure.Message);
        Assert.Contains("element 'button' action", failure.Message);
    }

    [Fact]
    public void EveryProblemOfAnArrayIsReportedTogether()
    {
        var failure = Assert.Throws<PressActionException>(() =>
            Write("""[{"kind":"toggleField","targetId":"#index"},{"kind":"spin"},{"kind":"toggleField","targetId":"#flag"}]"""));
        Assert.Equal(2, failure.Problems.Count);
        Assert.Contains("action[0]", failure.Problems[0]);
        Assert.Contains("action[1]", failure.Problems[1]);
    }

    [Fact]
    public void TheWrittenComponentsPassTheChecker()
    {
        var actions = """
            [{"kind":"toggleField","targetId":"#flag"},
             {"kind":"setValue","targetId":"#index","value":2},
             {"kind":"cycleValue","targetId":"#index","values":[0,1,2]},
             {"kind":"editColor","targetId":"#tint","alpha":true},
             {"kind":"dynamicImpulse","tag":"Open","target":"#target"}]
            """;
        string components = string.Join("\n    ", Write(actions).Split('\n'));
        string text = $$"""
            object Panel {
              slot Fields {
                ValueField<bool> as flag
                ValueField<int> as chosen
                ValueField<colorX> as tint
              }
              slot Target as target
              slot Press {
                Button
                {{components}}
              }
            }
            """;
        var result = Checker.Check(text, TestCatalog);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings) + "\n" + text);
    }

    [Fact]
    public void ACheckerCatchesAMemberTheCatalogLacks()
    {
        const string Text = "object Panel { slot Press { ButtonToggle { Target = null } } }";
        Assert.True(Checker.Check(Text, TestCatalog).HasErrors);
    }
}
