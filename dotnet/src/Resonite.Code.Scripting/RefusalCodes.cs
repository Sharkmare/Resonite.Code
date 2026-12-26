namespace Resonite.Code.Scripting;

public static class RefusalCodes
{
    public const string Syntax = "syntax";

    public const string UnboundedLoop = "unbounded-loop";

    public const string Recursion = "recursion";

    public const string Closure = "closure";

    public const string Exception = "exception";

    public const string DynamicProperty = "dynamic-property";

    public const string UnsupportedSyntax = "unsupported-syntax";

    public const string ReservedName = "reserved-name";

    public const string UnknownReceiver = "unknown-receiver";

    public const string ForeignReference = "foreign-reference";

    public const string Number = "number";

    public static readonly IReadOnlyList<string> All =
        [Syntax, UnboundedLoop, Recursion, Closure, Exception, DynamicProperty, UnsupportedSyntax, ReservedName, UnknownReceiver, ForeignReference, Number];
}
