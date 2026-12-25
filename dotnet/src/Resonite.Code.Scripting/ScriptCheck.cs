using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Scripting;

public sealed record ScriptFinding(string Code, Severity Severity, ScriptPosition Position, string Message, bool FromChecker)
{
    public override string ToString() => $"{Position}: {Severity.ToString().ToLowerInvariant()} {Code}: {Message}";
}

public sealed record ScriptCheckResult(TranspileResult Transpiled, CheckResult? Check, IReadOnlyList<ScriptFinding> Findings)
{
    public bool HasErrors => Findings.Any(finding => finding.Severity == Severity.Error);
}

public static class ScriptCheck
{
    public static ScriptCheckResult Check(string source, ScriptLanguage language, Catalog catalog, IEnumerable<ModuleDeclaration>? libraryModules = null)
    {
        var transpiled = ScriptTranspiler.Transpile(source, language);
        if (!transpiled.Succeeded)
        {
            var refusals = transpiled.Findings
                .Select(finding => new ScriptFinding(finding.Code, Severity.Error, finding.Position, finding.Message, false)).ToList();
            return new ScriptCheckResult(transpiled, null, refusals);
        }
        var check = Checker.Check(transpiled.Rcode!, catalog, libraryModules);
        var findings = check.Findings
            .Select(finding => new ScriptFinding(finding.Code, finding.Severity, transpiled.SourceOf(finding.Position.Line), finding.Message, true))
            .ToList();
        return new ScriptCheckResult(transpiled, check, findings);
    }
}
