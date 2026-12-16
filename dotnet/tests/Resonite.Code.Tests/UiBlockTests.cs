using System.Text.Json.Nodes;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;
using Resonite.Code.Ui;

namespace Resonite.Code.Tests;

/// <summary>A ui block lowers to the spec JSON UIX reads, and the printer writes it back.</summary>
public sealed class UiBlockTests
{
    private static readonly string SpecFolder = Path.Combine(RepositoryPaths.Root, "fixtures", "ui", "specs");

    public static TheoryData<string> Twins()
    {
        var names = new TheoryData<string>();
        foreach (var path in Directory.GetFiles(SpecFolder, "*.json").Order())
            names.Add(Path.GetFileNameWithoutExtension(path));
        return names;
    }

    private static JsonObject Json(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(SpecFolder, name + ".json")))!.AsObject();

    private static LoweredUi Lower(string source)
    {
        var result = UiText.Read(source);
        Assert.False(result.HasErrors, string.Join("\n", result.Findings) + "\n" + source);
        return Assert.Single(result.Uis);
    }

    [Theory]
    [MemberData(nameof(Twins))]
    public void TheTextTwinLowersToTheJsonSpec(string name)
    {
        var lowered = Lower(File.ReadAllText(Path.Combine(SpecFolder, name + ".rcode")));
        var json = Json(name);
        Assert.True(JsonNode.DeepEquals(json, lowered.Spec), $"{name}\nspec:   {json.ToJsonString()}\nlowered:{lowered.Spec.ToJsonString()}");
    }

    [Theory]
    [MemberData(nameof(Twins))]
    public void PrintingASpecAndLoweringItAgainIsAFixedPoint(string name)
    {
        string printed = UiPrinter.Print(Json(name));
        var lowered = Lower(printed);
        Assert.True(JsonNode.DeepEquals(Json(name), lowered.Spec));
        Assert.Equal(printed, UiPrinter.Print(lowered.Spec));
    }

    [Theory]
    [MemberData(nameof(Twins))]
    public void ThePrinterEndsEveryLineWithLineFeed(string name) => Assert.DoesNotContain('\r', UiPrinter.Print(Json(name)));

    [Fact]
    public void ADifferentPropGivesADifferentSpec()
    {
        string source = File.ReadAllText(Path.Combine(SpecFolder, "tabs.rcode"));
        Assert.Contains("selected = 1", source);
        var changed = Lower(source.Replace("selected = 1", "selected = 2"));
        Assert.False(JsonNode.DeepEquals(Json("tabs"), changed.Spec));
    }

    [Fact]
    public void ThePrinterRefusesWhatTheTextCannotHold()
    {
        var live = JsonNode.Parse("""{"spec":{"type":"canvas","children":[{"type":"button","action":{"kind":"toggleField","targetId":"ID1A2B00"}}]}}""")!.AsObject();
        Assert.Contains("live world", Assert.Throws<UiPrintException>(() => UiPrinter.Print(live)).Message);
        var odd = JsonNode.Parse("""{"spec":{"type":"canvas","props":{"size":{"a b":1}}}}""")!.AsObject();
        Assert.Contains("a b", Assert.Throws<UiPrintException>(() => UiPrinter.Print(odd)).Message);
    }

    [Fact]
    public void EveryPressActionOfTheParityCasesSurvivesTheText()
    {
        var definition = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.Root, "fixtures", "ui", "press_action_cases.json")))!.AsObject();
        foreach (var entry in definition["cases"]!.AsArray())
        {
            var action = entry!["action"]!;
            var spec = new JsonObject
            {
                ["name"] = "Press",
                ["spec"] = new JsonObject
                {
                    ["type"] = "canvas",
                    ["children"] = new JsonArray(
                        definition["elements"]!.AsArray().Select(element => element!.DeepClone()).Concat(
                            [new JsonObject { ["type"] = "button", ["id"] = "press", ["action"] = action.DeepClone() }]).ToArray()),
                },
            };
            string printed = UiPrinter.Print(spec);
            var lowered = Lower(printed);
            Assert.True(JsonNode.DeepEquals(spec, lowered.Spec), $"{entry["name"]}\n{printed}\n{lowered.Spec.ToJsonString()}");
        }
    }

    [Fact]
    public void SeveralPressLinesLowerToAnActionArray()
    {
        var lowered = Lower("""
            ui Pair {
              canvas {
                panel as flag
                button as both {
                  press toggle @flag.slot.ActiveSelf
                  press impulse "Go"
                }
              }
            }
            """);
        var action = lowered.Spec["spec"]!["children"]![1]!["action"]!.AsArray();
        Assert.Equal(["toggleField", "dynamicImpulse"], action.Select(node => node!["kind"]!.GetValue<string>()));
        Assert.Equal("#flag:slot", action[0]!["targetId"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("ui B { canvas { ui C { canvas } } }", "not inside another ui")]
    [InlineData("ui B { canvas { text { press toggle @x.Value } } }", "press stands on a button or a checkbox")]
    [InlineData("ui B { canvas { dropdown { press toggle @x.Value } } }", "press stands on a button or a checkbox")]
    [InlineData("ui B { canvas { button { press toggle @missing.Value } } }", "no element of this ui has that id")]
    [InlineData("ui B { canvas { panel as a\n panel as a } }", "already used")]
    [InlineData("ui B { canvas { slider { bind @later.Value }\n slider as later } }", "declared after this element")]
    [InlineData("ui B { canvas { repeat { count = 2\n panel as \"row{i}\" }\n button { press toggle @row.slot.ActiveSelf } } }", "no element of this ui has that id")]
    [InlineData("ui B { canvas { panel as inner\n repeat { count = 2\n slider as s }\n button { press toggle @s.Value } } }", "repeat template")]
    [InlineData("ui B { canvas\n canvas }", "holds one canvas")]
    [InlineData("ui B { panel }", "starts at a canvas")]
    [InlineData("ui B { canvas { size = float3(1, 2, 3) } }", "a ui value is a number")]
    [InlineData("ui B { canvas { parentId = \"ID1\" } }", "belongs to a live build")]
    [InlineData("ui B { canvas { button { press toggle @a.Value = 3 } } }", "")]
    [InlineData("ui B { canvas { button { press set @a.Value } } }", "expected '='")]
    [InlineData("ui B { canvas { button { press toggle @a.Value { alpha = true } } } }", "")]
    [InlineData("ui B { canvas { button as a { press edit @a.Tint { sparkle = true } } } }", "no option sparkle")]
    [InlineData("ui B { canvas { button { press cycle @a.Value = 3 } } }", "takes a list")]
    [InlineData("ui B { canvas { slider { bind @a.Value\n bind $X/Y } } }", "one bind")]
    public void AnInvalidBlockIsRefusedWhereItStands(string source, string reason)
    {
        var result = UiText.Read(source);
        Assert.True(result.HasErrors, "no finding for: " + source);
        if (reason.Length > 0)
            Assert.Contains(result.Findings, finding => finding.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void AProblemNamingAnElementFindsItsLine()
    {
        var lowered = Lower("ui Page {\n  canvas {\n    panel {\n      slider as gain\n      text\n    }\n  }\n}\n");
        Assert.Equal(4, lowered.Map.ForProblem("element 'gain': props.value is bad").Line);
        Assert.Equal(5, lowered.Map.ForProblem("element 'text#1': needs content").Line);
        Assert.Equal(1, lowered.Map.ForProblem("something unrelated").Line);
        Assert.Equal(3, lowered.Map.At("spec/children/0").Line);
    }

    [Fact]
    public void TheLoweredSpecHoldsNoLiveOnlyKey()
    {
        var lowered = Lower("ui Page preset none {\n  canvas { size = [1, 2] }\n}\n");
        Assert.Equal(["name", "stylePreset", "spec"], lowered.Spec.Select(entry => entry.Key));
    }

    [Fact]
    public void TheVarPropOfARepeatAndAStyleReadAsWritten()
    {
        var lowered = Lower("""
            ui Rows {
              styles { label { textColor = "text"; preferredHeight = 32 } }
              canvas {
                repeat { count = 2; var = "row"
                  text as "t{row}" style label { content = "Row {row1}" }
                }
                text style { use = "label"; preferredHeight = 20 }
              }
            }
            """);
        var repeat = lowered.Spec["spec"]!["children"]![0]!;
        Assert.Equal("row", repeat["props"]!["var"]!.GetValue<string>());
        Assert.Equal("label", repeat["children"]![0]!["style"]!.GetValue<string>());
        Assert.Equal("label", lowered.Spec["spec"]!["children"]![1]!["style"]!["$use"]!.GetValue<string>());
        Assert.Equal(32, lowered.Spec["styles"]!["label"]!["preferredHeight"]!.GetValue<int>());
    }

    [Fact]
    public void AnObjectWithoutAUiParsesAsBefore()
    {
        var file = Parser.Parse("object A { var Kit/Count: int = 3 }");
        Assert.Empty(file.Uis);
        Assert.Single(file.Objects);
    }
}

public sealed class UiVocabularyTests
{
    private static readonly UiVocabulary Names = UiVocabularyFile.Instance;

    private static string[] Messages(string source) =>
        UiText.Read(source, Names).Findings.Select(finding => finding.Message).ToArray();

    private static string[] Unaccepted(string source) =>
        UiText.Read(source, Names).Findings.Where(finding => finding.Code is FindingCodes.Syntax or FindingCodes.UiVocabulary).Select(finding => finding.Message).ToArray();

    [Fact]
    public void EveryListedTypePropAndStyleKeyIsAccepted()
    {
        foreach (var (type, names) in Names.Types)
        {
            string props = string.Join("\n", names.Props.Select(prop => $"{prop} = 1"));
            string element = type == "canvas" ? $"canvas {{ {props} }}" : $"canvas {{ {type} {{ {props} }} }}";
            Assert.Empty(Unaccepted($"ui Names {{ {element} }}"));
        }
        string keys = string.Join("\n", Names.StyleKeys.Select(key => $"{key} = 1"));
        Assert.Empty(Unaccepted($"ui Names {{ styles {{ all {{ {keys} }} }}\n canvas }}"));
    }

    [Fact]
    public void AnUnlistedNameIsRefusedWithTheListedOnes()
    {
        Assert.Contains(Messages("ui N { canvas { glowbox\n } }"), message => message.Contains("glowbox is not a UIX element type", StringComparison.Ordinal));
        Assert.Contains(Messages("ui N { canvas { panel { sparkle = 1 } } }"), message => message.Contains("sparkle is not a prop of panel; props: name", StringComparison.Ordinal));
        Assert.Contains(Messages("ui N { styles { s { glow = 1 } }\n canvas }"), message => message.Contains("glow is not a style key", StringComparison.Ordinal));
        Assert.Contains(Messages("ui N { canvas { slider { valueType = \"bigint\" } } }"), message => message.Contains("not a slider value type", StringComparison.Ordinal));
    }

    [Fact]
    public void ABindOrPressOnATypeThatTakesNoneIsRefused()
    {
        Assert.Contains(Messages("ui N { canvas { panel as a\n text { bind @a.Value } } }"), message => message.Contains("a text takes no bind", StringComparison.Ordinal));
        Assert.Contains(Messages("ui N { canvas { text { panel } } }"), message => message.Contains("a text holds no children", StringComparison.Ordinal));
    }

    [Fact]
    public void TheSpecFixturesPassTheVocabularyChecks()
    {
        foreach (var path in Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "fixtures", "ui", "specs"), "*.rcode"))
            Assert.Empty(UiText.Read(File.ReadAllText(path), Names).Findings);
    }

    [Fact]
    public void WithoutAVocabularyNoNameIsHeldToIt()
    {
        Assert.Empty(UiText.Read("ui N { canvas { glowbox } }").Findings);
    }

    [Fact]
    public void AFileOfAnotherFormatIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => UiVocabulary.Parse("""{"format":"other","formatVersion":1}"""));
    }
}

public sealed class NestedUiTests
{
    private static CheckResult Check(string source) =>
        Checker.Check(source, TestCatalog.Instance, uiVocabulary: UiVocabularyFile.Instance);

    private static string[] Codes(string source) => Check(source).Findings.Select(finding => $"{finding.Code}@{finding.Position.Line}").ToArray();

    private const string Hud = """
        object Panel {
          slot Display {
            ui Hud {
              canvas {
                slider as gain { value = 0.5 }
                panel as card
                repeat { count = 2
                  text as "label{i}"
                }
              }
            }
          }
          graph Follow {
            drive @gain.Value = 1
            drive @card_slot.Active = true
          }
        }
        """;

    [Fact]
    public void AUiParsesAsASlotItemAtAnyDepth()
    {
        var file = Parser.Parse(Hud);
        var display = Assert.IsType<SlotDeclaration>(file.Objects[0].Items[0]);
        var nested = Assert.IsType<UiSlotItem>(Assert.Single(display.Items));
        Assert.Equal("Hud", nested.Ui.Name);
        Assert.Empty(file.Uis);
        Assert.IsType<UiSlotItem>(Parser.Parse("object A {\n  ui B { canvas }\n}").Objects[0].Items[0]);
    }

    [Fact]
    public void AGraphInTheObjectNamesAnElementAndItsSlot()
    {
        Assert.DoesNotContain(Check(Hud).Findings, finding => finding.Code is FindingCodes.UndefinedReference or FindingCodes.DuplicateId or FindingCodes.Syntax);
    }

    [Fact]
    public void AnElementIdThatTheObjectAlreadyUsesIsADuplicate()
    {
        string source = Hud.Replace("graph Follow {", "slot Marker as gain\n  graph Follow {");
        Assert.Contains(Codes(source), code => code.StartsWith("duplicate-id@", StringComparison.Ordinal));
    }

    [Fact]
    public void TwoUisInOneObjectShareOneIdScope()
    {
        string source = """
            object A {
              ui One { canvas { slider as gain } }
              ui Two { canvas { slider as gain } }
            }
            """;
        Assert.Contains("duplicate-id@3", Codes(source));
    }

    [Fact]
    public void AnElementInARepeatTemplateIsNotAnObjectId()
    {
        string source = Hud.Replace("@card_slot.Active", "@label0.Value");
        Assert.Contains(Codes(source), code => code.StartsWith("undefined-reference@", StringComparison.Ordinal));
    }

    [Fact]
    public void AReferenceWithNoUiIsStillUndefined()
    {
        string source = "object A {\n  slot Plain\n  graph Follow {\n    drive @gain.Value = 1\n  }\n}\n";
        Assert.Contains(Codes(source), code => code.StartsWith("undefined-reference@", StringComparison.Ordinal));
    }

    [Fact]
    public void AnIdEndingInTheSlotSuffixIsRefused()
    {
        Assert.Contains(Codes("object A {\n  ui U { canvas { panel as card_slot } }\n}\n"), code => code.StartsWith("ui-structure@", StringComparison.Ordinal));
    }

    [Fact]
    public void ABrokenNestedUiIsReportedWhereItIs()
    {
        Assert.Contains("ui-placement@4", Codes("object A {\n  ui U {\n    canvas {\n      text { press toggle @x.Value }\n    }\n  }\n}\n"));
    }

    [Fact]
    public void AUiInsideAUiIsStillRefused()
    {
        Assert.Throws<SyntaxException>(() => Parser.Parse("object A {\n  ui U { canvas { ui V { canvas } } }\n}\n"));
    }
}

public sealed class UiSpliceTests
{
    private const string Source = """
        object Panel {
          slot Display {
            ui Hud {
              canvas {
                slider as gain
              }
            }
          }
          graph Follow {
            drive @gain.Value = 1
          }
        }
        """;

    private static readonly UiFragmentWriter FakeWriter = (ui, prefix, indent) =>
        $"{indent}slot {ui.Name} as {prefix}0 {{\n{indent}  Slider as gain\n{indent}  slot Frame as gain_slot\n{indent}}}\n";

    [Fact]
    public void ANestedUiBecomesTheWritersSlotItemAtItsIndent()
    {
        string expanded = UiSplice.Expand(Source, FakeWriter);
        Assert.DoesNotContain("canvas", expanded);
        var parsed = Parser.Parse(expanded);
        Assert.Empty(parsed.Uis);
        var display = Assert.IsType<SlotDeclaration>(parsed.Objects[0].Items[0]);
        var hud = Assert.IsType<SlotDeclaration>(Assert.Single(display.Items));
        Assert.Equal("ui1_0", hud.Id);
        Assert.Contains("    slot Hud as ui1_0 {\n      Slider as gain", expanded);
    }

    [Fact]
    public void TheExpandedObjectChecksWithItsGraphReferences()
    {
        var result = Checker.Check(UiSplice.Expand(Source, FakeWriter), TestCatalog.Instance);
        Assert.DoesNotContain(result.Findings, finding => finding.Code is FindingCodes.UndefinedReference or FindingCodes.DuplicateId or FindingCodes.Syntax);
    }

    [Fact]
    public void ThePrefixSkipsOneAnIdAlreadyStartsWith()
    {
        string source = Source.Replace("slot Display {", "slot Display as ui1_taken {");
        string seen = "";
        UiSplice.Expand(source, (ui, prefix, indent) => { seen = prefix; return FakeWriter(ui, prefix, indent); });
        Assert.Equal("ui2_", seen);
    }

    [Fact]
    public void EachUiGetsItsOwnPrefixAndASourceWithoutOneIsUnchanged()
    {
        var prefixes = new List<string>();
        string two = Source.Replace("  graph Follow {", "  ui Side { canvas { slider as other } }\n  graph Follow {");
        string expanded = UiSplice.Expand(two.Replace("@gain.Value", "@other.Value"), (ui, prefix, indent) => { prefixes.Add(prefix); return $"{indent}slot {ui.Name} as {prefix}0\n"; });
        var items = Parser.Parse(expanded).Objects[0].Items;
        Assert.Equal(["Display", "Side"], items.OfType<SlotDeclaration>().Select(slot => slot.Name));
        Assert.Equal("Hud", Assert.IsType<SlotDeclaration>(Assert.Single(items.OfType<SlotDeclaration>().First().Items)).Name);
        Assert.Equal(["ui1_", "ui2_"], prefixes);
        Assert.Equal("object A {\n}\n", UiSplice.Expand("object A {\n}\n", FakeWriter));
    }

    [Fact]
    public void AUiThatDoesNotCheckIsRefusedWithItsFindings()
    {
        var failure = Assert.Throws<UiSpliceException>(() => UiSplice.Expand("object A {\n  ui U { panel }\n}\n", FakeWriter));
        Assert.Contains(failure.Findings, finding => finding.Code == FindingCodes.UiStructure);
    }
}
