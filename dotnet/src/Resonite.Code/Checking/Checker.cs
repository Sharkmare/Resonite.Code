using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;
using Resonite.Code.Ui;

namespace Resonite.Code.Checking;

public static class Checker
{
    public static CheckResult Check(string source, Catalog catalog, IEnumerable<ModuleDeclaration>? libraryModules = null, UiVocabulary? uiVocabulary = null)
    {
        CodeFile file;
        try
        {
            file = Parser.Parse(source);
        }
        catch (SyntaxException exception)
        {
            return new CheckResult(null, [new Finding(FindingCodes.Syntax, Severity.Error, exception.Position, exception.Message)], []);
        }

        return Check(file, catalog, libraryModules, uiVocabulary);
    }

    public static CheckResult Check(CodeFile file, Catalog catalog, IEnumerable<ModuleDeclaration>? libraryModules = null, UiVocabulary? uiVocabulary = null)
    {
        var findings = new FindingList();
        var modules = new Dictionary<string, ModuleDeclaration>(StringComparer.Ordinal);
        foreach (var module in libraryModules ?? [])
            modules[module.Name] = module;
        var declaredHere = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in file.Modules)
        {
            if (!declaredHere.Add(module.Name))
                findings.Error(FindingCodes.NameTwice, module.Position, $"the module {module.Name} is declared twice");
            modules[module.Name] = module;
        }

        var objects = new List<ObjectModel>();
        foreach (var declaration in file.Objects)
            objects.Add(new ObjectChecker(catalog, findings, modules, uiVocabulary).Check(declaration));
        foreach (var graph in file.Graphs)
            new GraphChecker(catalog, findings, modules, null).CheckGraph(graph);
        foreach (var module in file.Modules)
            new GraphChecker(catalog, findings, modules, null).CheckModule(module);
        var uis = file.Uis.Select(ui => UiChecker.Check(ui, findings, uiVocabulary)).OfType<LoweredUi>().ToList();

        var ordered = findings.Items.OrderBy(finding => finding.Position.Line).ThenBy(finding => finding.Position.Column).ToList();
        return new CheckResult(file, ordered, objects, findings.Operators, uis);
    }

    public static bool IsValidVariableName(string name)
    {
        // FrooxEngine.DynamicVariableHelper.IsValidName allows only space, '-', '.' and '_' among symbols.
        if (string.IsNullOrWhiteSpace(name))
            return true;
        foreach (var character in name)
        {
            if (character is ' ' or '-' or '.' or '_')
                continue;
            if (char.IsSymbol(character) || char.IsPunctuation(character) || char.IsWhiteSpace(character))
                return false;
        }

        return true;
    }

    // `DynamicVariableHelper.ParsePath` splits at the first '/', so a second one makes the name invalid.
    public static string? VariablePathProblem(string path)
    {
        var slash = path.IndexOf('/');
        var space = slash < 0 ? null : path[..slash];
        var name = slash < 0 ? path : path[(slash + 1)..];
        if (string.IsNullOrWhiteSpace(name))
            return $"the variable path '{path}' has no variable name";
        if (space is not null && !IsValidVariableName(space))
            return $"the space name '{space}' holds a character the engine refuses";
        if (!IsValidVariableName(name))
            return $"the variable name '{name}' holds a character the engine refuses; only letters, digits, spaces, '-', '.' and '_' bind, and only the first '/' separates the space";
        return null;
    }

    internal static string Suggest(string wanted, IEnumerable<string> known)
    {
        var close = known.Distinct()
            .Select(name => (Name: name, Distance: Distance(wanted.ToLowerInvariant(), name.ToLowerInvariant())))
            .Where(candidate => candidate.Distance <= Math.Max(2, wanted.Length / 3) || candidate.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            .OrderBy(candidate => candidate.Distance)
            .Take(3)
            .Select(candidate => candidate.Name)
            .ToList();
        return close.Count == 0 ? "" : $"; close: {string.Join(", ", close)}";
    }

    private static int Distance(string first, string second)
    {
        var previous = new int[second.Length + 1];
        var current = new int[second.Length + 1];
        for (var column = 0; column <= second.Length; column++)
            previous[column] = column;
        for (var row = 1; row <= first.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= second.Length; column++)
            {
                var cost = first[row - 1] == second[column - 1] ? 0 : 1;
                current[column] = Math.Min(Math.Min(current[column - 1] + 1, previous[column] + 1), previous[column - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[second.Length];
    }
}

// Shared by every checker of one file, so findings and resolved operators collect in one place.
internal sealed class FindingList
{
    public List<Finding> Items { get; } = [];

    public Dictionary<Expression, ResolvedOperator> Operators { get; } = new(ReferenceEqualityComparer.Instance);

    public void Error(string code, SourcePosition position, string message) => Items.Add(new Finding(code, Severity.Error, position, message));

    public void Warning(string code, SourcePosition position, string message) => Items.Add(new Finding(code, Severity.Warning, position, message));

    public void Rounded(Expression value, string type, string owner)
    {
        foreach (var (position, message) in ValueShapes.Roundings(value, type))
        {
            var finding = new Finding(FindingCodes.RoundedNumber, Severity.Warning, position, $"{owner}: {message}");
            // A literal's type is asked for more than once.
            if (!Items.Any(item => item.Code == finding.Code && item.Position == position))
                Items.Add(finding);
        }
    }
}
