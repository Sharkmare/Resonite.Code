using Resonite.Code.Scripting;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.TypeScript.Tests;

public sealed class TranspilerTests
{
    private static string Rcode(string typeScript)
    {
        var result = Transpiler.Transpile(typeScript);
        Assert.True(result.Succeeded, string.Join("\n", result.Findings));
        Parser.Parse(result.Rcode!);
        return result.Rcode!;
    }

    private static string GraphBody(string steps) => $$"""
        const box = object("Box");
        box.variable<int>("Box/Count", 0);
        box.variable<bool>("Box/Open", false);
        box.graph("Logic", () => {
          runs(HostUser());
          let count = StoredValue<int>();
          when(ButtonEvents().Pressed, () => {
        {{steps}}
          });
        });
        """;

    [Fact]
    public void ACountedForIsAForNodeWhoseIterationIsTheIndex()
    {
        var text = Rcode(GraphBody("""
            for (let i = 0; i < 3; i++) {
              $["Box/Count"] = i;
            }
            for (let i = 0; i < $["Box/Count"]; i += 1) {
              count = i * 2;
            }
            """));
        Assert.Contains("For(Count = 3) as i {", text);
        Assert.Contains("LoopIteration {", text);
        Assert.Contains("$Box/Count := i.Iteration", text);
        Assert.Contains("For(Count = $Box/Count) as i {", text);
        Assert.Contains("count := i.Iteration * 2", text);
    }

    [Fact]
    public void AnElementOfAListIsIndexedOnlyOnAReference()
    {
        var text = Rcode("""
            const tabs = object("Tabs");
            const tab = tabs.add(Button, { ColorDrivers: [{ NormalColor: colorX(1, 1, 1, 1, sRGB) }] });
            tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.ColorDrivers[0x0].NormalColor });
            """);
        Assert.Contains("TargetField = @tab.ColorDrivers[0].NormalColor", text);

        var computed = Transpiler.Transpile("""
            const tabs = object("Tabs");
            const tab = tabs.add(Button, {});
            tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.ColorDrivers[1.5].NormalColor });
            """);
        Assert.Equal(RefusalCodes.UnsupportedSyntax, Assert.Single(computed.Findings).Code);

        var graph = Transpiler.Transpile(GraphBody("""
              $["Box/Count"] = [1, 2][0];
            """));
        Assert.False(graph.Succeeded);
    }

    [Fact]
    public void ANestedComponentTypeIsNamedThroughItsDeclaringTypes()
    {
        var text = Rcode("""
            const rig = object("Rig");
            rig.add(FieldDriveBase.Proxy<float3>, {});
            rig.add(DynamicTypeVariable, { Value: typeof FieldDriveBase.Proxy<float3> });
            """);
        Assert.Contains("FieldDriveBase.Proxy<float3> {}", text);
        Assert.Contains("Value = typeof(FieldDriveBase.Proxy<float3>)", text);
    }

    [Fact]
    public void AReusedLoopIndexIsTheCheckersNameTwiceAtTheSecondLoop()
    {
        var result = TypeScriptCheck.Check(GraphBody("""
            for (let i = 0; i < 3; i++) {
              count = i;
            }
            for (let i = 0; i < 2; i++) {
              count = i;
            }
            """), Paths.TestCatalog);
        var twice = Assert.Single(result.Findings, finding => finding.Code == FindingCodes.NameTwice);
        Assert.Equal(11, twice.Position.Line);
        Assert.DoesNotContain("i_", result.Transpiled.Rcode!);
    }

    [Fact]
    public void SlotsAndComponentsKeepTheOrderTheyAreDeclaredIn()
    {
        var text = Rcode("""
            const box = object("Box");
            const lid = box.slot("Lid");
            box.add(BoxMesh);
            lid.add(BoxCollider);
            const base = box.slot("Base");
            box.add(MeshRenderer);
            lid.slot("Hinge");
            base.add(BoxCollider);
            lid.add(TouchButton);
            box.variable<int>("Box/Count", 0);
            """);
        Assert.Equal("""
            object Box as box {
              slot Lid as lid {
                BoxCollider
                slot Hinge
                TouchButton
              }
              BoxMesh
              slot Base as base {
                BoxCollider
              }
              MeshRenderer
              var Box/Count: int = 0
            }

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void ElseIfChainsStayOneStatement()
    {
        var text = Rcode(GraphBody("""
            if ($["Box/Open"]) {
              count = 1;
            } else if ($["Box/Count"] > 2) {
              count = 2;
            } else {
              count = 3;
            }
            """));
        Assert.Contains("} else if $Box/Count > 2 {", text);
        Assert.Contains("} else {", text);
        var check = Checker.Check(text, Paths.TestCatalog);
        Assert.DoesNotContain(check.Findings, finding => finding.Code == FindingCodes.Syntax);
    }

    [Fact]
    public void CompoundWritesAndIncrementsReadTheTargetAgain()
    {
        var text = Rcode(GraphBody("""
            count += 2;
            count++;
            $["Box/Count"] -= count;
            count *= 1 + 2;
            """));
        Assert.Contains("count := count + 2", text);
        Assert.Contains("count := count + 1", text);
        Assert.Contains("$Box/Count := $Box/Count - count", text);
        Assert.Contains("count := count * (1 + 2)", text);
    }

    [Fact]
    public void OperatorsKeepTheirGroupingAndTypeScriptEqualityIsEquality()
    {
        var text = Rcode(GraphBody("""
            count = (1 + 2) * 3;
            count = 1 - (2 - 3);
            count = 1 - 2 - 3;
            $["Box/Open"] = !($["Box/Open"] && true) === false;
            $["Box/Open"] = $["Box/Count"] !== 4 ? true : false;
            """));
        Assert.Contains("count := (1 + 2) * 3", text);
        Assert.Contains("count := 1 - (2 - 3)", text);
        Assert.Contains("count := 1 - 2 - 3", text);
        Assert.Contains("$Box/Open := !($Box/Open && true) == false", text);
        Assert.Contains("$Box/Open := $Box/Count != 4 ? true : false", text);
    }

    [Fact]
    public void AnUndeclaredVariableTakesItsTypeFromAnAssertion()
    {
        var text = Rcode(GraphBody("""
            ($["Game/Score"] as int) = ($["Game/Best"] as int) + 1;
            $["Game/Has Space"] = true;
            """));
        Assert.Contains("$(Game/Score: int) := $(Game/Best: int) + 1", text);
        Assert.Contains("$\"Game/Has Space\" := true", text);
    }

    [Fact]
    public void LiteralsAreWrittenInResoniteCodeForms()
    {
        var text = Rcode("""
            import { object } from "resonite";
            const box = object("Box", { Tag: 'it\'s "boxed"\t' });
            box.add(ValueField<int>, { Value: 0x1F });
            box.add(ValueField<int>, { Value: 1_000 });
            box.add(ValueField<float>, { Value: .5 });
            box.add(ValueField<string>, { Value: `plain` });
            """);
        Assert.Contains("Tag = \"it's \\\"boxed\\\"\\t\"", text);
        Assert.Contains("Value = 31", text);
        Assert.Contains("Value = 1000", text);
        Assert.Contains("Value = 0.5", text);
        Assert.Contains("Value = \"plain\"", text);
    }

    [Fact]
    public void FlagsJoinInAValueAndAreRefusedInAGraph()
    {
        Assert.Contains("Flags = Left | Right", Rcode("""
            const box = object("Box");
            box.add(Grabbable, { Flags: Left | Right });
            """));
        var refused = Transpiler.Transpile(GraphBody("count = 1 | 2;"));
        Assert.Equal(RefusalCodes.UnsupportedSyntax, Assert.Single(refused.Findings).Code);
    }

    [Fact]
    public void ALineBreakEndsAStatementWithoutASemicolon()
    {
        var text = Rcode("""
            const box = object("Box")
            const lid = box.slot("Lid")
            lid.add(BoxCollider, {
              Size: float3(1, 1, 1)
            })
            box.graph("Logic", () => {
              runs(HostUser())
              let count = StoredValue<int>()
              when(ButtonEvents().Pressed, () => {
                count = count
                  + 1
                count++
              })
            })
            """);
        Assert.Contains("slot Lid as lid {\n    BoxCollider { Size = float3(1, 1, 1) }\n  }", text);
        Assert.Contains("count := count + 1\n", text);
        Assert.Equal(2, text.Split("count := count + 1").Length - 1);
        var broken = Transpiler.Transpile("const box = object(\"Box\") const lid = box.slot(\"Lid\")");
        Assert.Equal(RefusalCodes.Syntax, Assert.Single(broken.Findings).Code);
    }

    [Fact]
    public void ASlotPropertyIsAnArgumentOrAnAssignment()
    {
        var text = Rcode("""
            const box = object("Box", { Scale: 2 });
            const lid = box.slot("Lid", { Active: false });
            lid.Position = float3(0, 1, 0);
            """);
        Assert.Contains("object Box as box {\n  Scale = 2\n  slot Lid as lid {\n    Active = false\n    Position = float3(0, 1, 0)\n  }\n}", text);
    }

    [Fact]
    public void CommentsAboveAStatementCarryOver()
    {
        var text = Rcode("""
            // The box everything sits in.
            const box = object("Box");
            // Its lid.
            box.slot("Lid");
            """);
        Assert.StartsWith("// The box everything sits in.\nobject Box as box {\n  // Its lid.\n  slot Lid\n}", text);
    }

    [Fact]
    public void AModuleListsItsInputsAndOutputsInOrder()
    {
        var text = Rcode("""
            function ScaleUser(user: User, scale: float, seconds: float = 0.5, held: Slot | null = unwired, Trigger: impulse): { Started: impulse; Finished: impulse; ratio: float } {
              runs(HostUser());
              when(Trigger, () => {
                SetUserScale({ User: user, Scale: scale, Seconds: seconds }, {
                  Next: () => { emit("Started"); },
                });
              });
              return { ratio: scale / 2 };
            }
            """);
        Assert.Equal("""
            module ScaleUser {
              in user: User
              in scale: float
              in seconds: float = 0.5
              in held: Slot? = unwired
              in Trigger: impulse
              out Started: impulse
              out Finished: impulse
              runs HostUser()
              when Trigger {
                SetUserScale(User = user, Scale = scale, Seconds = seconds) {
                  Next {
                    emit Started
                  }
                }
              }
              out ratio: float = scale / 2
            }

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void ViaNamesTheOperationAndKeepsTheOutputBlocks()
    {
        var text = Rcode(GraphBody("""
            via(If({ Condition: true }), "Run", { OnTrue: () => { count = 1; } });
            const wait = StartAsyncTask();
            fire(wait, "*");
            """));
        Assert.Contains("If(Condition = true) via Run {", text);
        Assert.Contains("OnTrue {", text);
        Assert.Contains("StartAsyncTask() as wait", text);
        Assert.Contains("fire wait via *", text);
    }

    [Fact]
    public void AFindingIsGivenAtTheTypeScriptLine()
    {
        var result = TypeScriptCheck.Check("""
            const box = object("Box");

            box.add(BoxColider);
            """, Paths.TestCatalog);
        var finding = Assert.Single(result.Findings);
        Assert.Equal((FindingCodes.UnknownComponent, 3), (finding.Code, finding.Position.Line));
        Assert.True(finding.FromChecker);
    }

    [Fact]
    public void AClassWithNoBodyIsASyntaxError()
    {
        var finding = Assert.Single(Transpiler.Transpile("const a = class").Findings);
        Assert.Equal((RefusalCodes.Syntax, 1), (finding.Code, finding.Position.Line));
    }

    [Fact]
    public void AStringContinuationCountsAsALine()
    {
        var result = Transpiler.Transpile("const s = \"a\\\nb\";\nclass A {}\n");
        Assert.Contains(result.Findings, finding => finding.Position.Line == 3);
    }

    [Fact]
    public void AnEscapePastTheLastCodePointIsASyntaxError()
    {
        var finding = Assert.Single(Transpiler.Transpile("const s = \"\\u{110000}\";").Findings);
        Assert.Equal((RefusalCodes.Syntax, 1), (finding.Code, finding.Position.Line));
    }

    [Theory]
    [InlineData(">>=")]
    [InlineData(">>>=")]
    public void AShiftAssignmentIsRefusedNotASyntaxError(string shift)
    {
        var finding = Assert.Single(Transpiler.Transpile($"graph(\"G\", () => {{ when(ButtonEvents().Pressed, () => {{\n  x {shift} 1;\n}}); }});\n").Findings, finding => finding.Position.Line == 2);
        Assert.Equal(RefusalCodes.UnsupportedSyntax, finding.Code);
    }

    [Fact]
    public void ACastReadsAPlainTemplatePath()
    {
        var result = Transpiler.Transpile("graph(\"G\", () => { when(ButtonEvents().Pressed, () => {\n  $[\"Total\"] = ($[`Game/Score`] as int);\n}); });\n");
        Assert.Empty(result.Findings);
        Assert.Contains("$(Game/Score: int)", result.Rcode);
    }

    [Theory]
    [InlineData("via(If({ Condition: true }), \"R}un\")", "via(If({ Condition: c }), \"Run\")", 30)]
    [InlineData("fire(wait, \"let\")", "fire(wait, \"Run\")", 12)]
    public void ABadOperationNameIsRefusedWhereItStands(string step, string usage, int column)
    {
        var source = $"graph(\"G\", () => {{ when(ButtonEvents().Pressed, () => {{\n{step};\n}}); }});\n";
        var finding = Assert.Single(Transpiler.Transpile(source).Findings);
        Assert.Equal((2, column), (finding.Position.Line, finding.Position.Column));
        Assert.Contains(usage, finding.Message);
    }
}
