using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Scripting;

// Operator is "idiv" for whole division asked for by name.
public sealed record OperatorUse(string Operator, ScriptPosition Position, bool WholeLiterals, bool NonNegativeLiterals)
{
    public SourcePosition Written { get; init; }
}

public static class OperatorReview
{
    public const string WholeDivision = "whole-division";
    public const string RemainderSign = "remainder-sign";
    public const string BooleanOperands = "boolean-operands";

    public static bool IsWholeNumber(string type)
    {
        var scalar = type.TrimEnd('?').TrimEnd('2', '3', '4');
        return scalar is "int" or "uint" or "long" or "ulong" or "short" or "ushort" or "byte" or "sbyte";
    }

    public static ScriptFinding Finding(string code, Severity severity, OperatorUse use, string message) => new(code, severity, use.Position, message, false);
}
