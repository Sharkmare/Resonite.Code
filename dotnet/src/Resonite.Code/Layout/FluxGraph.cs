namespace Resonite.Code.Layout;

/// <summary>What an input reads picks its relay: <c>ValueRelay{T}</c>, <c>ObjectRelay{T}</c>, or none.</summary>
public enum InputKind
{
    Value,
    Object,
    Other,
}

/// <summary>Where a data wire ends on its node, since only a fixed input takes a relay.</summary>
public enum InputShape
{
    Input,
    Reference,
    ListElement,
}

/// <summary>A `ProtoFlux.Core` impulse kind, which picks CallRelay, AsyncCallRelay, ContinuationRelay or none.</summary>
public enum ImpulseKind
{
    Call,
    AsyncCall,
    Continuation,
    Other,
}

/// <summary>A node with its type, panel size, name and Content, all of which a copy of the node carries.</summary>
public sealed record FluxNode(string Id, string Type, PanelSize Panel, string? Name = null, NodeContent? Content = null);

/// <summary>A value a node member holds beyond its wires.</summary>
public abstract record NodeValue;

/// <summary>A constant member of Type, as in <c>ValueInput{float}.Value = 2</c>.</summary>
public sealed record LiteralNodeValue(Syntax.Expression Value, string Type) : NodeValue;

/// <summary>A reference member pointing at an element of the object: a slot, a component or a member.</summary>
public sealed record ElementNodeValue(Syntax.ReferenceExpression Reference) : NodeValue;

/// <summary>Reference is null when its <c>GlobalReference{T}</c> or <c>GlobalValue{T}</c> companion is empty or driven.</summary>
public sealed record GlobalNodeValue(Syntax.ReferenceExpression? Reference, string Type, Syntax.Expression? Value = null) : NodeValue
{
    public bool HoldsValue => Value is not null;
}

/// <summary>Member values, and for a drive node the field or companion it drives.</summary>
public sealed record NodeContent(IReadOnlyDictionary<string, NodeValue> Members, Syntax.ReferenceExpression? DriveTarget = null, CompanionTarget? DrivesCompanion = null)
{
    public static NodeContent Empty { get; } = new(new Dictionary<string, NodeValue>());
}

/// <summary>The companion of NodeId's global Port, as a drive target.</summary>
public sealed record CompanionTarget(string NodeId, string Port);

/// <summary>A data wire from Source into Target's TargetPort, SourceOutput null when the source is read whole.</summary>
public sealed record DataWire(string Source, string? SourceOutput, string Target, string TargetPort, InputKind Kind, string? ValueType,
    InputShape Shape = InputShape.Input);

/// <summary>An impulse wire into Target, TargetOperation null for the node's own operation.</summary>
public sealed record ImpulseWire(string Source, string SourcePort, string Target, ImpulseKind Kind, bool TargetIsSynchronous, bool ListElement = false,
    string? TargetOperation = null);

/// <summary>Wires stay in port order because the layout stacks them in that order.</summary>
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

    /// <summary>The type without assembly tags or namespaces: <c>ValueInput{float}</c>.</summary>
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
