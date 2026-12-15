using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Resonite.Code.Syntax;

namespace Resonite.Code.Tests;

/// <summary>Holds the editor grammar to the lexer, so no keyword is left unhighlighted.</summary>
public sealed partial class EditorGrammarTests
{
    private static readonly string GrammarPath = Path.Combine(RepositoryPaths.Root, "editors", "grammar", "rcode.tmLanguage.json");

    [GeneratedRegex(@"^\\b\((?:\?:)?(?<words>[a-z|]+)\)\\b$")]
    private static partial Regex WordAlternation();

    [Fact]
    public void GrammarHighlightsExactlyTheLexerKeywords()
    {
        var repository = JsonNode.Parse(File.ReadAllText(GrammarPath))!["repository"]!;
        var words = new[] { "keywords", "constants" }
            .SelectMany(rule => repository[rule]!["patterns"]!.AsArray())
            .Select(pattern => WordAlternation().Match(pattern!["match"]!.GetValue<string>()))
            .Where(match => match.Success)
            .SelectMany(match => match.Groups["words"].Value.Split('|'))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(Lexer.Keywords.Order(StringComparer.Ordinal), words.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void GrammarIsForRcodeFiles()
    {
        var grammar = JsonNode.Parse(File.ReadAllText(GrammarPath))!;
        Assert.Equal("source.rcode", grammar["scopeName"]!.GetValue<string>());
        Assert.Equal(["rcode"], grammar["fileTypes"]!.AsArray().Select(type => type!.GetValue<string>()));
    }
}
