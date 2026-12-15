using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;
using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

/// <summary>A finding about a TypeScript file: a refusal of the transpiler, or a finding of the Resonite Code checker
/// given back at the TypeScript line its Resonite Code line came from.</summary>
public sealed record TypeScriptFinding(string Code, Severity Severity, TsPosition Position, string Message, bool FromChecker)
{
    public override string ToString() => $"{Position}: {Severity.ToString().ToLowerInvariant()} {Code}: {Message}";
}

public sealed record TypeScriptCheckResult(TranspileResult Transpiled, CheckResult? Check, IReadOnlyList<TypeScriptFinding> Findings)
{
    public bool HasErrors => Findings.Any(finding => finding.Severity == Severity.Error);
}

public static class TypeScriptCheck
{
    /// <summary>Transpiles the file and, when nothing was refused, checks the Resonite Code it gave. The checker is the one
    /// backend every language shares: a TypeScript file holds when its Resonite Code holds.</summary>
    public static TypeScriptCheckResult Check(string source, Catalog catalog, IEnumerable<ModuleDeclaration>? libraryModules = null)
    {
        var transpiled = Transpiler.Transpile(source);
        if (!transpiled.Succeeded)
        {
            var refusals = transpiled.Findings
                .Select(finding => new TypeScriptFinding(finding.Code, Severity.Error, finding.Position, finding.Message, false)).ToList();
            return new TypeScriptCheckResult(transpiled, null, refusals);
        }
        var check = Checker.Check(transpiled.Rcode!, catalog, libraryModules);
        var findings = check.Findings
            .Select(finding => new TypeScriptFinding(finding.Code, finding.Severity, transpiled.SourceOf(finding.Position.Line), finding.Message, true))
            .ToList();
        return new TypeScriptCheckResult(transpiled, check, findings);
    }
}
