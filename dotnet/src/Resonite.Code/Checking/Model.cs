using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;
using Resonite.Code.Ui;

namespace Resonite.Code.Checking;

public enum Severity
{
    Error,
    Warning,
}

public sealed record Finding(string Code, Severity Severity, SourcePosition Position, string Message)
{
    public override string ToString() => $"{Position}: {(Severity == Severity.Error ? "error" : "warning")} {Code}: {Message}";
}

public static class FindingCodes
{
    public const string Syntax = "syntax";
    public const string UnknownComponent = "unknown-component";
    public const string UnknownType = "unknown-type";
    public const string UnknownMember = "unknown-member";
    public const string MemberKind = "member-kind";
    public const string ComputedMember = "computed-member";
    public const string ValueShape = "value-shape";
    public const string UnsupportedMember = "unsupported-member";
    public const string SlotProperty = "slot-property";
    public const string DuplicateId = "duplicate-id";
    public const string UndefinedReference = "undefined-reference";
    public const string ReferenceType = "reference-type";
    public const string VariablePath = "variable-path";
    public const string VariableTwice = "variable-twice";
    public const string UnusedExternal = "unused-external";
    public const string DriveConflict = "drive-conflict";
    public const string UnknownNode = "unknown-node";
    public const string UnknownPort = "unknown-port";
    public const string UnknownOutput = "unknown-output";
    public const string UnknownOperation = "unknown-operation";
    public const string UndefinedName = "undefined-name";
    public const string NameTwice = "name-twice";
    public const string MissingRunner = "missing-runner";
    public const string MissingInput = "missing-input";
    public const string WriteTarget = "write-target";
    public const string UnusedInput = "unused-input";
    public const string EmitOutsideModule = "emit-outside-module";
    public const string TypeMismatch = "type-mismatch";
    public const string UnknownOperator = "unknown-operator";
    public const string DelegateTarget = "delegate-target";
    public const string TypeArgument = "type-argument";
    public const string EngineAdds = "engine-adds";
    public const string DecimalCast = "decimal-cast";
    public const string RoundedNumber = "rounded-number";
    public const string UiStructure = "ui-structure";
    public const string UiValue = "ui-value";
    public const string UiPlacement = "ui-placement";
    public const string UiVocabulary = "ui-vocabulary";
}

// A slot property, with the value type the engine's Slot holds it as (FrooxEngine.Slot).
public static class SlotProperties
{
    public static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Position"] = "float3",
        ["Rotation"] = "floatQ",
        ["Scale"] = "float3",
        ["Active"] = "bool",
        ["Persistent"] = "bool",
        ["Tag"] = "string",
        ["OrderOffset"] = "long",
    };

    // Name reads through @slot.Member too, though the slot line sets it rather than a property.
    public static string? ReadableType(string member) => member == "Name" ? "string" : Types.GetValueOrDefault(member);
}

public sealed class ObjectSlot(string name, string? id, SourcePosition position)
{
    public string Name { get; } = name;

    public string? Id { get; } = id;

    public SourcePosition Position { get; } = position;

    public List<PropertyItem> Properties { get; } = [];

    public List<ObjectComponent> Components { get; } = [];

    public List<ObjectSlot> Children { get; } = [];

    public List<GraphDeclaration> Graphs { get; } = [];

    public List<UiDeclaration> Uis { get; } = [];
}

public sealed record ObjectMemberValue(CatalogMember Member, Expression Value, SourcePosition Position);

// Binding is null for a type the catalog does not know, which gets an unknown-component finding.
public sealed class ObjectComponent(TypeName type, BoundComponent? binding, string? id, SourcePosition position)
{
    public TypeName Type { get; } = type;

    public BoundComponent? Binding { get; } = binding;

    public string? Id { get; } = id;

    public SourcePosition Position { get; } = position;

    public List<ObjectMemberValue> Members { get; } = [];
}

public abstract record ObjectElement(string Id, SourcePosition Position);

public sealed record SlotElement(string Id, ObjectSlot Slot, SourcePosition Position) : ObjectElement(Id, Position);

public sealed record ComponentElement(string Id, ObjectComponent Component, SourcePosition Position) : ObjectElement(Id, Position);

public sealed record ExternalElement(string Id, ExternalItem Item, BoundComponent? Binding, SourcePosition Position) : ObjectElement(Id, Position)
{
    public bool IsSlot => Item.Type.Name == "Slot" && Item.Type.Arguments.Count == 0;
}

public sealed record UiElementElement(string Id, UiElement Element, SourcePosition Position) : ObjectElement(Id, Position);

public sealed record GraphElement(string Id, GraphDeclaration Graph, SourcePosition Position) : ObjectElement(Id, Position);

internal static class ObjectElements
{
    public static BoundComponent? BoundComponent(this ObjectElement element) => element switch
    {
        ComponentElement component => component.Component.Binding,
        ExternalElement external => external.Binding,
        _ => null,
    };

    public static string? TypeName(this ObjectElement element) =>
        element is SlotElement or ExternalElement { IsSlot: true } ? "Slot" : element.BoundComponent()?.DisplayName;
}

public sealed class ObjectModel(ObjectDeclaration declaration, ObjectSlot root)
{
    public ObjectDeclaration Declaration { get; } = declaration;

    public ObjectSlot Root { get; } = root;

    public Dictionary<string, ObjectElement> Elements { get; } = new(StringComparer.Ordinal);

    // Variable path to its declared type, for $Path reads in the object's graphs.
    public Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal);
}

// Operators maps each operator expression of the file's graphs to the engine node it stands for.
public sealed record CheckResult(CodeFile? File, IReadOnlyList<Finding> Findings, IReadOnlyList<ObjectModel> Objects, IReadOnlyDictionary<Expression, ResolvedOperator>? Operators = null,
    IReadOnlyList<LoweredUi>? UiBlocks = null)
{
    public IReadOnlyList<LoweredUi> Uis => UiBlocks ?? [];

    public bool HasErrors => Findings.Any(finding => finding.Severity == Severity.Error);
}
