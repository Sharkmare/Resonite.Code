namespace Resonite.Code.Layout;

/// <summary>What an input reads, which picks its relay: ValueRelay&lt;T&gt;, ObjectRelay&lt;T&gt;, or none.</summary>
public enum InputKind
{
    Value,
    Object,
    Other,
}

/// <summary>Where a data wire ends on its node; only a fixed input takes a relay.</summary>
public enum InputShape
{
    Input,
    Reference,
    ListElement,
}

/// <summary>An impulse output's ProtoFlux.Core kind, which picks its relay: CallRelay, AsyncCallRelay, ContinuationRelay, or none.</summary>
public enum ImpulseKind
{
    Call,
    AsyncCall,
    Continuation,
    Other,
}

/// <summary>A node with its type, panel size, name and Content, which a copy of the node carries too.</summary>
public sealed record FluxNode(string Id, string Type, PanelSize Panel, string? Name = null, NodeContent? Content = null);

/// <summary>A value a node member holds beyond its wires.</summary>
public abstract record NodeValue;

/// <summary>A constant member, of Type: ValueInput&lt;float&gt;.Value = 2.</summary>
public sealed record LiteralNodeValue(Syntax.Expression Value, string Type) : NodeValue;

/// <summary>A reference member pointing at an element of the object: a slot, a component or one of its members.</summary>
public sealed record ElementNodeValue(Syntax.ReferenceExpression Reference) : NodeValue;

/// <summary>A global port, read through a GlobalReference&lt;Type&gt; or GlobalValue&lt;Type&gt; companion on the node's slot; Reference is null when the companion is left empty or driven.</summary>
public sealed record GlobalNodeValue(Syntax.ReferenceExpression? Reference, string Type, Syntax.Expression? Value = null) : NodeValue
{
    public bool HoldsValue => Value is not null;
}

/// <summary>What a node holds beyond its wires: member values, and for a drive node the field or companion it drives.</summary>
public sealed record NodeContent(IReadOnlyDictionary<string, NodeValue> Members, Syntax.ReferenceExpression? DriveTarget = null, CompanionTarget? DrivesCompanion = null)
{
    public static NodeContent Empty { get; } = new(new Dictionary<string, NodeValue>());
}

/// <summary>The companion of NodeId's global Port, as a drive target.</summary>
public sealed record CompanionTarget(string NodeId, string Port);

/// <summary>A data wire into Target's TargetPort from Source's SourceOutput, null when the source is read whole.</summary>
public sealed record DataWire(string Source, string? SourceOutput, string Target, string TargetPort, InputKind Kind, string? ValueType,
    InputShape Shape = InputShape.Input);

/// <summary>An impulse wire from Source's SourcePort into Target's TargetOperation, null for the node's own operation.</summary>
public sealed record ImpulseWire(string Source, string SourcePort, string Target, ImpulseKind Kind, bool TargetIsSynchronous, bool ListElement = false,
    string? TargetOperation = null);

/// <summary>A ProtoFlux graph as the layout reads it, wires in port order because the layout stacks them in that order.</summary>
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

    /// <summary>The type without assembly tags or namespaces: `ValueInput&lt;float&gt;`.</summary>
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
