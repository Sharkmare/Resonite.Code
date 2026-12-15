using System.Text.RegularExpressions;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

/// <summary>Replace Start up to End (exclusive, line and column from 1) with Text.</summary>
public sealed record QuickFix(string Title, SourcePosition Start, SourcePosition End, string Text);

/// <summary>Edits that fix a finding, read from what the checker says about it.</summary>
public static partial class QuickFixes
{
    public const string Runner = "GetActiveUserSelf()";

    [GeneratedRegex("; close: (.+)$")]
    private static partial Regex CloseNames();

    [GeneratedRegex("'([A-Za-z_][A-Za-z0-9_]*)'")]
    private static partial Regex QuotedName();

    public static IEnumerable<QuickFix> ForFinding(string code, string message, SourcePosition start, DocumentIndex index)
    {
        if (CloseNames().Match(message) is { Success: true } close)
        {
            var wrong = WrongWord(message, start, index.Source);
            if (wrong is { } found)
            {
                foreach (var name in close.Groups[1].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries))
                {
                    var replacement = Catalog.KeyBaseName(name);
                    if (replacement != found.Word)
                        yield return new QuickFix($"Replace {found.Word} with {replacement}", found.Start, new SourcePosition(found.Start.Line, found.Start.Column + found.Word.Length), replacement);
                }
            }
        }

        if (code == FindingCodes.MissingRunner && RunnerFix(start.Line, index) is { } runner)
            yield return runner;
    }

    // `runs GetActiveUserSelf()` as the first line of the graph the finding is in, indented as its items are.
    private static QuickFix? RunnerFix(int line, DocumentIndex index)
    {
        var graph = index.Graphs.Where(block => !block.IsModule && block.Open.Line <= line && line < block.CloseLine)
            .OrderByDescending(block => block.Open.Line).FirstOrDefault();
        if (graph is null)
            return null;
        var source = index.Source;
        var indent = "";
        for (var candidate = graph.Open.Line + 1; candidate < graph.CloseLine && candidate <= source.LineCount; candidate++)
        {
            var text = source.Line(candidate);
            if (text.Trim().Length == 0)
                continue;
            indent = text[..(text.Length - text.TrimStart().Length)];
            break;
        }

        if (indent.Length == 0)
        {
            var header = source.Line(graph.Header.Line);
            indent = header[..(header.Length - header.TrimStart().Length)] + "  ";
        }

        var afterBrace = new SourcePosition(graph.Open.Line, graph.Open.Column + 1);
        var rest = source.Line(graph.Open.Line)[graph.Open.Column..];
        var inserted = $"\n{indent}runs {Runner}" + (rest.Trim().Length > 0 && !rest.TrimStart().StartsWith("//", StringComparison.Ordinal) ? $"\n{indent}" : "");
        return new QuickFix($"Name the wearer as runner: runs {Runner}", afterBrace, afterBrace, inserted);
    }

    // The word the range starts on, else the name the message quotes: `@panel.Positon` starts at the `@`, not the word.
    private static (string Word, SourcePosition Start)? WrongWord(string message, SourcePosition start, SourceText source)
    {
        var line = source.Line(start.Line);
        var at = start.Column - 1;
        if (at < line.Length && Lexer.IsIdentifierStart(line[at]))
        {
            var end = at;
            while (end < line.Length && Lexer.IsIdentifierPart(line[end]))
                end++;
            return (line[at..end], start);
        }

        foreach (Match quoted in QuotedName().Matches(message))
        {
            var found = WholeWord(line, quoted.Groups[1].Value, Math.Max(0, at));
            if (found >= 0)
                return (quoted.Groups[1].Value, new SourcePosition(start.Line, found + 1));
        }

        return null;
    }

    private static int WholeWord(string line, string word, int from)
    {
        for (var found = line.IndexOf(word, from, StringComparison.Ordinal); found >= 0; found = line.IndexOf(word, found + 1, StringComparison.Ordinal))
        {
            var before = found == 0 || !Lexer.IsIdentifierPart(line[found - 1]);
            var after = found + word.Length >= line.Length || !Lexer.IsIdentifierPart(line[found + word.Length]);
            if (before && after)
                return found;
        }

        return -1;
    }
}
