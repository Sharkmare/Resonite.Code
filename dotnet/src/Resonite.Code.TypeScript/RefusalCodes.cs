namespace Resonite.Code.TypeScript;

/// <summary>Only what ProtoFlux cannot say is refused here; a graph it can say but gets wrong is the checker's.</summary>
public static class RefusalCodes
{
    public const string Syntax = "syntax";

    /// <summary>A loop with no count ProtoFlux could give a For node: while, do, for-in, for-of, a for of any other shape.</summary>
    public const string UnboundedLoop = "unbounded-loop";

    /// <summary>A module use is a copy of its nodes, so a module that reaches itself would copy without end.</summary>
    public const string Recursion = "recursion";

    /// <summary>A function value: ProtoFlux has no value that is a piece of graph.</summary>
    public const string Closure = "closure";

    /// <summary>throw or try: ProtoFlux has no exceptions.</summary>
    public const string Exception = "exception";

    /// <summary>A property named at run time: a graph's wires and a component's members are fixed when it is built.</summary>
    public const string DynamicProperty = "dynamic-property";

    public const string UnsupportedSyntax = "unsupported-syntax";

    /// <summary>A name that is a Resonite Code keyword, which the text cannot write as an id or a name.</summary>
    public const string ReservedName = "reserved-name";

    /// <summary>A slot, component or graph added to something that is not an object or slot declared above.</summary>
    public const string UnknownReceiver = "unknown-receiver";

    /// <summary>An id of another object, or of any object from a graph outside one: ids only reach inside their own object.</summary>
    public const string ForeignReference = "foreign-reference";

    public static readonly IReadOnlyList<string> All =
        [Syntax, UnboundedLoop, Recursion, Closure, Exception, DynamicProperty, UnsupportedSyntax, ReservedName, UnknownReceiver, ForeignReference];
}
