using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Ui;

/// <summary>The ui blocks of a text, checked and lowered, with every finding in line order.</summary>
public sealed record UiTextResult(IReadOnlyList<Finding> Findings, IReadOnlyList<LoweredUi> Uis)
{
    public bool HasErrors => Findings.Any(finding => finding.Severity == Severity.Error);
}

/// <summary>Reads the ui blocks of a text without a catalog: a host that only writes UIX needs none.</summary>
public static class UiText
{
    public static UiTextResult Read(string source, UiVocabulary? vocabulary = null)
    {
        CodeFile file;
        try
        {
            file = Parser.Parse(source);
        }
        catch (SyntaxException exception)
        {
            return new UiTextResult([new Finding(FindingCodes.Syntax, Severity.Error, exception.Position, exception.Message)], []);
        }

        var findings = new FindingList();
        var uis = file.Uis.Select(ui => UiChecker.Check(ui, findings, vocabulary)).OfType<LoweredUi>().ToList();
        return new UiTextResult(findings.Items.OrderBy(finding => finding.Position.Line).ThenBy(finding => finding.Position.Column).ToList(), uis);
    }
}
