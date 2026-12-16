using System.Text;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Ui;

/// <summary>Writes one lowered ui as an object's slot item, naming generated ids from the prefix.</summary>
public delegate string UiFragmentWriter(LoweredUi ui, string generatedIdPrefix, string indent);

public sealed class UiSpliceException(IReadOnlyList<Finding> findings) : Exception(string.Join("\n", findings.Select(finding => finding.ToString())))
{
    public IReadOnlyList<Finding> Findings { get; } = findings;
}

/// <summary>Replaces each ui block nested in an object by the slot item a writer makes of it.</summary>
public static class UiSplice
{
    public static string Expand(string source, UiFragmentWriter writer, UiVocabulary? vocabulary = null)
    {
        var file = Parser.Parse(source);
        var nested = new List<UiDeclaration>();
        foreach (var declaration in file.Objects)
            CollectUis(declaration.Items, nested);
        if (nested.Count == 0)
            return source;

        var tokens = Lexer.Tokenize(source);
        var names = tokens.Where(token => token.Kind is TokenKind.Identifier or TokenKind.String).Select(token => token.Text).ToList();
        var findings = new FindingList();
        var spans = new List<(int Start, int End, string Text)>();
        var lineStarts = LineStarts(source);
        for (int index = 0; index < nested.Count; index++)
        {
            var lowered = UiChecker.Check(nested[index], findings, vocabulary);
            if (lowered is null || findings.Items.Any(finding => finding.Severity == Severity.Error))
                continue;
            var (start, end) = SpanOf(nested[index], tokens, lineStarts);
            string prefix = FreePrefix(index + 1, names);
            string indent = new(' ', Math.Min(Indentation(source, start), 64));
            string fragment = writer(lowered, prefix, indent);
            spans.Add((start, end, fragment.TrimStart(' ').TrimEnd('\r', '\n')));
        }

        if (findings.Items.Any(finding => finding.Severity == Severity.Error))
            throw new UiSpliceException(findings.Items.Where(finding => finding.Severity == Severity.Error).ToList());
        var result = new StringBuilder(source);
        foreach (var (start, end, text) in spans.OrderByDescending(span => span.Start))
            result.Remove(start, end - start).Insert(start, text);
        return result.ToString();
    }

    private static string FreePrefix(int number, List<string> names)
    {
        while (true)
        {
            string prefix = $"ui{number}_";
            if (!names.Any(name => name.StartsWith(prefix, StringComparison.Ordinal)))
                return prefix;
            number++;
        }
    }

    private static void CollectUis(IReadOnlyList<SlotItem> items, List<UiDeclaration> found)
    {
        foreach (var item in items)
        {
            if (item is UiSlotItem nested)
                found.Add(nested.Ui);
            else if (item is SlotDeclaration slot)
                CollectUis(slot.Items, found);
        }
    }

    private static List<int> LineStarts(string source)
    {
        var starts = new List<int> { 0 };
        for (int index = 0; index < source.Length; index++)
            if (source[index] == '\n')
                starts.Add(index + 1);
        return starts;
    }

    private static int OffsetOf(SourcePosition position, List<int> lineStarts) => lineStarts[position.Line - 1] + position.Column - 1;

    private static (int Start, int End) SpanOf(UiDeclaration ui, List<Token> tokens, List<int> lineStarts)
    {
        int first = tokens.FindIndex(token => token.Position == ui.Position);
        int depth = 0;
        for (int index = first; index < tokens.Count; index++)
        {
            if (tokens[index].IsSymbol("{"))
                depth++;
            else if (tokens[index].IsSymbol("}") && --depth == 0)
                return (OffsetOf(ui.Position, lineStarts), OffsetOf(tokens[index].Position, lineStarts) + 1);
        }

        throw new InvalidOperationException("a ui block parsed but its closing brace was not found");
    }

    private static int Indentation(string source, int offset)
    {
        int lineStart = source.LastIndexOf('\n', Math.Max(offset - 1, 0)) + 1;
        int width = 0;
        while (lineStart + width < offset && source[lineStart + width] == ' ')
            width++;
        return width;
    }
}
