using Resonite.Code.Syntax;

namespace Resonite.Code.Tests;

public sealed class RcodeTextTests
{
    [Theory]
    [InlineData("plain_name", "plain_name")]
    [InlineData("slot", "\"slot\"")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("1st", "\"1st\"")]
    [InlineData("", "\"\"")]
    public void ANameIsBareOnlyWhenItLexesAsOneIdentifier(string name, string written) => Assert.Equal(written, RcodeText.Name(name));

    [Fact]
    public void AStringParsesBackToItself()
    {
        const string text = "quote \" slash \\ line\n tab\t bell\u0007 end";
        var literal = Assert.IsType<LiteralExpression>(Parser.ParseExpression(RcodeText.String(text)));
        Assert.Equal(text, literal.Value);
    }

    [Theory]
    [InlineData(0.1f, "0.1")]
    [InlineData(-0.0f, "-0.0")]
    [InlineData(float.NaN, null)]
    public void AFloatIsItsShortestExactText(float value, string? written) => Assert.Equal(written, RcodeText.Float(value));
}
