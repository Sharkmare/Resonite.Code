namespace Resonite.Code.TypeScript;

/// <summary>What the transpiler refuses. Each code names something ProtoFlux has no way to say, or a form of TypeScript
/// outside the subset; anything ProtoFlux can say but the graph gets wrong is left to the Resonite Code checker.</summary>
public static class RefusalCodes
{
    /// <summary>The text does not parse as TypeScript.</summary>
    public const string Syntax = "syntax";

    /// <summary>A loop with no count ProtoFlux could give a For node: while, do, for-in, for-of, a for of any other shape.</summary>
    public const string UnboundedLoop = "unbounded-loop";

    /// <summary>A module that reaches itself through its own uses. A module use is a copy of its nodes, so it cannot nest itself.</summary>
    public const string Recursion = "recursion";

    /// <summary>A function value: ProtoFlux has no value that is a piece of graph.</summary>
    public const string Closure = "closure";

    /// <summary>throw or try: ProtoFlux has no exceptions.</summary>
    public const string Exception = "exception";

    /// <summary>A property named at run time: a graph's wires and a component's members are fixed when it is built.</summary>
    public const string DynamicProperty = "dynamic-property";

    /// <summary>TypeScript outside the subset, the construct named.</summary>
    public const string UnsupportedSyntax = "unsupported-syntax";

    /// <summary>A name that is a Resonite Code keyword, which the text cannot write as an id or a name.</summary>
    public const string ReservedName = "reserved-name";

    /// <summary>A slot, component or graph added to something that is not an object or slot declared above.</summary>
    public const string UnknownReceiver = "unknown-receiver";

    public static readonly IReadOnlyList<string> All =
        [Syntax, UnboundedLoop, Recursion, Closure, Exception, DynamicProperty, UnsupportedSyntax, ReservedName, UnknownReceiver];
}
