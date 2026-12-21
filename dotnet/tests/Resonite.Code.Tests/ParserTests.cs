using Resonite.Code.Syntax;

namespace Resonite.Code.Tests;

public sealed class ParserTests
{
    [Fact]
    public void AListIndexPicksAnElementWhoseMemberIsReferenced()
    {
        var reference = Assert.IsType<ReferenceExpression>(Parser.ParseExpression("@tab.ColorDrivers[2].NormalColor"));
        Assert.Equal(["ColorDrivers", "NormalColor"], reference.Members);
        Assert.Equal(2, reference.ListIndex);
        Assert.Equal("@tab.ColorDrivers[2].NormalColor", reference.ToString());
        Assert.Null(Assert.IsType<ReferenceExpression>(Parser.ParseExpression("@tab.ColorDrivers")).ListIndex);
    }

    [Fact]
    public void AListIndexPastIntIsASyntaxError()
    {
        var error = Assert.Throws<SyntaxException>(() => Parser.ParseExpression("@tab.ColorDrivers[2147483648].NormalColor"));
        Assert.Contains("a list index is an int", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@body.BlendShapeWeights[3]", 1)]
    [InlineData("@tab.ColorDrivers[0].NormalColor", 2)]
    public void AListIndexNamesAFieldElementOrAMemberOfAStructureElement(string text, int members)
    {
        var reference = Assert.IsType<ReferenceExpression>(Parser.ParseExpression(text));
        Assert.NotNull(reference.ListIndex);
        Assert.Equal(members, reference.Members.Count);
        Assert.Equal(text, reference.ToString());
    }

    [Fact]
    public void GenericCallIsACallAndLessThanIsAComparison()
    {
        Assert.IsType<CallExpression>(Parser.ParseExpression("ValueSmoothLerp<float3>(Input = a, Speed = 6)"));
        var comparison = Assert.IsType<BinaryExpression>(Parser.ParseExpression("a < b"));
        Assert.Equal("<", comparison.Operator);
        Assert.IsType<BinaryExpression>(Parser.ParseExpression("count < limit && ready"));
    }

    [Fact]
    public void PrecedenceGroupsProductsBeforeSumsAndAndBeforeOr()
    {
        var sum = Assert.IsType<BinaryExpression>(Parser.ParseExpression("a + b * c"));
        Assert.Equal("+", sum.Operator);
        Assert.Equal("*", Assert.IsType<BinaryExpression>(sum.Right).Operator);
        var or = Assert.IsType<BinaryExpression>(Parser.ParseExpression("a || b && c"));
        Assert.Equal("||", or.Operator);
        var left = Assert.IsType<BinaryExpression>(Parser.ParseExpression("a - b - c"));
        Assert.Equal("c", Assert.IsType<NameExpression>(left.Right).Name);
    }

    [Fact]
    public void MinusOnANumberIsPartOfTheConstant()
    {
        var literal = Assert.IsType<LiteralExpression>(Parser.ParseExpression("-0.04"));
        Assert.Equal(-0.04, literal.Value);
        var whole = Assert.IsType<LiteralExpression>(Parser.ParseExpression("-3"));
        Assert.Equal(-3m, whole.Value);
        Assert.IsType<UnaryExpression>(Parser.ParseExpression("-speed"));
    }

    [Fact]
    public void VariablePathsStopAtASpaceAndTakeATypeInParentheses()
    {
        var condition = Assert.IsType<ConditionalExpression>(Parser.ParseExpression("$Door/IsOpen ? 1 : 0"));
        Assert.Equal("Door/IsOpen", Assert.IsType<VariableExpression>(condition.Condition).Path);
        var typed = Assert.IsType<VariableExpression>(Parser.ParseExpression("$(Game/Score: int)"));
        Assert.Equal("int", typed.Type!.Name);
        var quoted = Assert.IsType<VariableExpression>(Parser.ParseExpression("$\"Door/Is Open\""));
        Assert.Equal("Door/Is Open", quoted.Path);
    }

    [Fact]
    public void ReferencesKeepTheirMemberPath()
    {
        var reference = Assert.IsType<ReferenceExpression>(Parser.ParseExpression("@leave_guard.TargetUser.User"));
        Assert.Equal(["TargetUser", "User"], reference.Members);
        var output = Assert.IsType<MemberExpression>(Parser.ParseExpression("button.GlobalPoint"));
        Assert.Equal("GlobalPoint", output.Member);
    }

    [Fact]
    public void StringsUnescape()
    {
        var literal = Assert.IsType<LiteralExpression>(Parser.ParseExpression("\"a\\\"b\\n\\u0041\""));
        Assert.Equal("a\"b\nA", literal.Value);
    }

    [Fact]
    public void LineBreaksContinueAfterAnOperatorAndInsideParentheses()
    {
        var file = Parser.Parse("graph G {\n  let total = 1 +\n    2\n  let call = Round_Float(\n    N = total)\n}\n");
        var items = file.Graphs[0].Items;
        Assert.Equal(2, items.Count);
        Assert.IsType<BinaryExpression>(Assert.IsType<LetItem>(items[0]).Value);
    }

    [Fact]
    public void SemicolonsSeparateMembers()
    {
        var file = Parser.Parse("object A { BoxCollider { Size = float3(1, 1, 1); Mass = 2 } }");
        var component = Assert.IsType<ComponentItem>(file.Objects[0].Items[0]);
        Assert.Equal(["Size", "Mass"], component.Members.Select(member => member.Name));
    }

    [Fact]
    public void ImpulseChainsNestOutputsAndSteps()
    {
        var file = Parser.Parse("""
            graph G {
              when ButtonEvents().Pressed {
                StartAsyncTask() as wait {
                  TaskStart {
                    DelayUpdatesOrSecondsFloat(Duration = 3)
                  }
                }
                if ready { fire wait } else if other { emit Done } else { count := count + 1 }
              }
            }
            """);
        var when = Assert.IsType<WhenItem>(file.Graphs[0].Items[0]);
        var node = Assert.IsType<NodeStep>(when.Steps[0]);
        Assert.Equal("wait", node.Name);
        Assert.Equal("TaskStart", node.Outputs[0].Output);
        var branch = Assert.IsType<IfStep>(when.Steps[1]);
        Assert.IsType<FireStep>(branch.Then[0]);
        var elseIf = Assert.IsType<IfStep>(branch.Else![0]);
        Assert.IsType<WriteStep>(elseIf.Else![0]);
    }

    [Fact]
    public void ExternalsTakeWhereAndIndex()
    {
        var file = Parser.Parse("object A {\n  external sprite: SpriteProvider = \"Root\" where FixedSize = 8, Name = \"x\" index 2\n}\n");
        var external = Assert.IsType<ExternalItem>(file.Objects[0].Items[0]);
        Assert.Equal(2, external.Where.Count);
        Assert.Equal(2L, external.Index);
    }

    [Theory]
    [InlineData("\uFEFFobject A {}", 1)]
    [InlineData("object A {\n  BoxCollider {\n}\n", 4)]
    [InlineData("object A { slot \"open }", 1)]
    [InlineData("graph G {\n  let x = 1 2\n}", 2)]
    [InlineData("object A { Position = 1.5x }", 1)]
    [InlineData("graph G { out x: float = 1 }", 1)]
    public void MalformedTextIsRefusedWithItsLine(string source, int line)
    {
        var exception = Assert.Throws<SyntaxException>(() => Parser.Parse(source));
        Assert.Equal(line, exception.Position.Line);
    }
}
