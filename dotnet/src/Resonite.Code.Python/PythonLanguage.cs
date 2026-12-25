using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Python.Syntax;
using Resonite.Code.Scripting;
using Resonite.Code.Syntax;

namespace Resonite.Code.Python;

public static class Transpiler
{
    internal static readonly ScriptLanguage Language = new(PyParser.Parse, PythonWording.Instance, Review);

    public static TranspileResult Transpile(string source) => ScriptTranspiler.Transpile(source, Language);

    // Each operator that would mean something else in ProtoFlux than it does in Python.
    private static ScriptFinding? Review(OperatorUse use, string? type) => use.Operator switch
    {
        "/" when type is null => Warning(OperatorReview.WholeDivision, use, "the types of this / are not known here; on two whole numbers ProtoFlux drops the fraction"),
        "/" when OperatorReview.IsWholeNumber(type) => Error(OperatorReview.WholeDivision, use,
            $"/ on {type} drops the fraction in ProtoFlux, where Python gives a float: write a float operand, or idiv(a, b) for whole division"),
        "idiv" when type is null => Warning(OperatorReview.WholeDivision, use, "the types of this idiv are not known here; it divides whole numbers only"),
        "idiv" when !OperatorReview.IsWholeNumber(type) => Error(OperatorReview.WholeDivision, use, $"idiv divides whole numbers, and this gives {type}: write /"),
        "%" when !use.NonNegativeLiterals => Warning(OperatorReview.RemainderSign, use,
            "% takes the sign of the dividend in ProtoFlux and of the divisor in Python; they differ when one side is negative"),
        "&&" or "||" or "!" when type is null => Warning(OperatorReview.BooleanOperands, use, $"what {Name(use)} works on is not known here; it takes bool only"),
        "&&" or "||" or "!" when type != "bool" => Error(OperatorReview.BooleanOperands, use,
            $"{Name(use)} on {type}: Python gives back an operand and ProtoFlux does not; compare first, so each side is a bool"),
        _ => null,
    };

    private static string Name(OperatorUse use) => use.Operator switch { "&&" => "and", "||" => "or", _ => "not" };

    private static ScriptFinding Warning(string code, OperatorUse use, string message) => OperatorReview.Finding(code, Severity.Warning, use, message);

    private static ScriptFinding Error(string code, OperatorUse use, string message) => OperatorReview.Finding(code, Severity.Error, use, message);
}

public static class PythonCheck
{
    public static ScriptCheckResult Check(string source, Catalog catalog, IEnumerable<ModuleDeclaration>? libraryModules = null) =>
        ScriptCheck.Check(source, Transpiler.Language, catalog, libraryModules);
}
