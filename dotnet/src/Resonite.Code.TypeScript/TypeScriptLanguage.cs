using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Scripting;
using Resonite.Code.Syntax;
using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

public static class Transpiler
{
    internal static readonly ScriptLanguage Language = new(TsParser.Parse, TypeScriptWording.Instance, Review);

    public static TranspileResult Transpile(string source) => ScriptTranspiler.Transpile(source, Language);

    // In TypeScript int / int gives a fraction, in ProtoFlux a whole number.
    private static ScriptFinding? Review(OperatorUse use, string? type) =>
        use.Operator == "/" && type is not null && OperatorReview.IsWholeNumber(type)
            ? OperatorReview.Finding(OperatorReview.WholeDivision, Severity.Warning, use,
                $"/ on {type} is whole division in ProtoFlux and drops the fraction; write a float operand to keep it")
            : null;
}

public static class TypeScriptCheck
{
    public static ScriptCheckResult Check(string source, Catalog catalog, IEnumerable<ModuleDeclaration>? libraryModules = null) =>
        ScriptCheck.Check(source, Transpiler.Language, catalog, libraryModules);
}
