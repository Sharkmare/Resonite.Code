namespace Resonite.Code.Layout;

/// <summary>What an input port reads, which decides the relay that can carry its wire: a SyncRef to an
/// INodeValueOutput&lt;T&gt; takes ValueRelay&lt;T&gt;, one to an INodeObjectOutput&lt;T&gt; takes ObjectRelay&lt;T&gt;, and anything
/// else (a Variable, a collection) keeps its wire.</summary>
public enum InputKind
{
    Value,
    Object,
    Other,
}

/// <summary>Where on its node a data wire ends: a fixed input, a node reference, or an element of a list port. Only a
/// fixed input takes a relay.</summary>
public enum InputShape
{
    Input,
    Reference,
    ListElement,
}

/// <summary>The kind of an impulse output in ProtoFlux.Core, which decides its relay: Call takes CallRelay, AsyncCall takes
/// AsyncCallRelay, a Continuation into a synchronous operation takes ContinuationRelay, and anything else (a resumption)
/// keeps its wire.</summary>
public enum ImpulseKind
{
    Call,
    AsyncCall,
    Continuation,
    Other,
}

/// <summary>A node: its id, its type (the short form is enough, `ValueInput&lt;float&gt;`), its panel size and the name it
/// carries. Payload is the caller's own data about the node (values, global references); a copy of the node carries it
/// too, so it reads the same field and evaluates the same.</summary>
public sealed record FluxNode(string Id, string Type, PanelSize Panel, string? Name = null, object? Payload = null);

/// <summary>A data wire into Target's TargetPort from Source. SourceOutput names the output read, or is null when the
/// source is read whole (a node with one output). ValueType is the T of the value or object the port reads.</summary>
public sealed record DataWire(string Source, string? SourceOutput, string Target, string TargetPort, InputKind Kind, string? ValueType,
    InputShape Shape = InputShape.Input);

/// <summary>An impulse wire from Source's SourcePort into Target. TargetIsSynchronous is true when the operation it fires
/// is a synchronous one (a ContinuationRelay is).</summary>
public sealed record ImpulseWire(string Source, string SourcePort, string Target, ImpulseKind Kind, bool TargetIsSynchronous, bool ListElement = false);

/// <summary>A ProtoFlux graph as the layout reads it. Nodes are in build order; Reads holds each node's data wires in its
/// port order and Impulses each node's impulse outputs in their order, because inputs stack and fired nodes follow in
/// that order. Driven names the nodes a drive targets, which are never copied.</summary>
public sealed class FluxGraph
{
    public List<FluxNode> Nodes { get; } = [];

    public List<DataWire> Reads { get; } = [];

    public List<ImpulseWire> Impulses { get; } = [];

    public HashSet<string> Driven { get; } = new(StringComparer.Ordinal);

    public FluxGraph Clone()
    {
        var copy = new FluxGraph();
        copy.Nodes.AddRange(Nodes);
        copy.Reads.AddRange(Reads);
        copy.Impulses.AddRange(Impulses);
        copy.Driven.UnionWith(Driven);
        return copy;
    }

    /// <summary>The type without assembly tags or namespaces: `[ProtoFluxBindings]FrooxEngine.X.ValueInput&lt;float&gt;` is
    /// `ValueInput&lt;float&gt;`.</summary>
    public static string ShortType(string type) =>
        System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(type, @"\[[^\]]*\]", ""), @"[A-Za-z0-9_`]+\.", "");

    /// <summary>The type's family: the short type before its type arguments.</summary>
    public static string Family(string type)
    {
        string shortType = ShortType(type);
        int arguments = shortType.IndexOfAny(['<', '`']);
        return arguments < 0 ? shortType : shortType[..arguments];
    }
}
