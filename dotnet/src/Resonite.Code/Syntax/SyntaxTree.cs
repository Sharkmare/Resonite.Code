namespace Resonite.Code.Syntax;

public sealed record CodeFile(IReadOnlyList<ObjectDeclaration> Objects, IReadOnlyList<GraphDeclaration> Graphs, IReadOnlyList<ModuleDeclaration> Modules,
    IReadOnlyList<UiDeclaration>? UiBlocks = null)
{
    public IReadOnlyList<UiDeclaration> Uis => UiBlocks ?? [];
}

public sealed record TypeName(string Name, IReadOnlyList<TypeName> Arguments, bool Nullable, SourcePosition Position)
{
    public string BaseName => Name;

    public override string ToString()
    {
        var text = Arguments.Count == 0 ? Name : $"{Name}<{string.Join(", ", Arguments)}>";
        return Nullable ? text + "?" : text;
    }
}

public abstract record SlotItem(SourcePosition Position);

public sealed record ObjectDeclaration(string Name, string? Id, IReadOnlyList<SlotItem> Items, SourcePosition Position);

public sealed record PropertyItem(string Name, Expression Value, SourcePosition Position) : SlotItem(Position);

public sealed record MemberAssignment(string Name, Expression Value, SourcePosition Position);

public sealed record ComponentItem(TypeName Type, string? Id, IReadOnlyList<MemberAssignment> Members, SourcePosition Position) : SlotItem(Position);

public sealed record SlotDeclaration(string Name, string? Id, IReadOnlyList<SlotItem> Items, SourcePosition Position) : SlotItem(Position);

public sealed record UiSlotItem(UiDeclaration Ui) : SlotItem(Ui.Position);

public sealed record SpaceItem(string Name, string? Id, SourcePosition Position) : SlotItem(Position);

public sealed record VariableItem(string Path, TypeName Type, Expression? Value, string? Id, SourcePosition Position) : SlotItem(Position);

public sealed record ExternalItem(string Id, TypeName Type, string Path, IReadOnlyList<MemberAssignment> Where, long? Index, SourcePosition Position) : SlotItem(Position);

public sealed record GraphDeclaration(string Name, string? Id, IReadOnlyList<GraphItem> Items, SourcePosition Position) : SlotItem(Position);

public sealed record ModuleDeclaration(string Name, IReadOnlyList<GraphItem> Items, SourcePosition Position);

public abstract record GraphItem(SourcePosition Position);

public sealed record RunsItem(Expression User, SourcePosition Position) : GraphItem(Position);

// Type is null for an impulse input, and DefaultUnwired is the "= unwired" form.
public sealed record InputItem(string Name, TypeName? Type, Expression? Default, bool DefaultUnwired, SourcePosition Position) : GraphItem(Position)
{
    public bool IsImpulse => Type is null;
}

public sealed record OutputItem(string Name, TypeName? Type, Expression? Value, SourcePosition Position) : GraphItem(Position)
{
    public bool IsImpulse => Type is null;
}

public sealed record LetItem(string Name, Expression Value, SourcePosition Position) : GraphItem(Position);

public sealed record WhenItem(Expression Entry, IReadOnlyList<Step> Steps, SourcePosition Position) : GraphItem(Position);

public sealed record DriveItem(ReferenceExpression Target, Expression Value, SourcePosition Position) : GraphItem(Position);

public abstract record Step(SourcePosition Position);

public sealed record OutputBlock(string Output, IReadOnlyList<Step> Steps, SourcePosition Position);

public sealed record NodeStep(CallExpression Call, string? Via, string? Name, IReadOnlyList<OutputBlock> Outputs, SourcePosition Position) : Step(Position);

public sealed record WriteStep(Expression Target, Expression Value, SourcePosition Position) : Step(Position);

public sealed record IfStep(Expression Condition, IReadOnlyList<Step> Then, IReadOnlyList<Step>? Else, SourcePosition Position) : Step(Position);

public sealed record FireStep(string Name, string? Via, SourcePosition Position) : Step(Position);

public sealed record EmitStep(string Output, SourcePosition Position) : Step(Position);

public abstract record Expression(SourcePosition Position);

public enum LiteralKind
{
    Boolean,
    Integer,
    Number,
    String,
    Null,
}

// An Integer holds a decimal so every integer type's range can be checked.
public sealed record LiteralExpression(LiteralKind Kind, object? Value, SourcePosition Position) : Expression(Position)
{
    // The text of a number too small for a double, whose Value is zero.
    public string? RoundedAway { get; init; }
}

public sealed record NameExpression(string Name, SourcePosition Position) : Expression(Position);

/// <summary>ListIndex picks an element of the list Members[0], whose member Members[1] may then name.</summary>
public sealed record ReferenceExpression(string Id, IReadOnlyList<string> Members, SourcePosition Position, int? ListIndex = null) : Expression(Position)
{
    public override string ToString() =>
        "@" + Id + string.Concat(Members.Select((member, index) => "." + member + (index == 0 && ListIndex is { } element ? $"[{element}]" : "")));
}

public sealed record VariableExpression(string Path, TypeName? Type, SourcePosition Position) : Expression(Position);

public sealed record Argument(string? Name, Expression Value, SourcePosition Position);

public sealed record CallExpression(TypeName Type, IReadOnlyList<Argument> Arguments, SourcePosition Position) : Expression(Position);

public sealed record MemberExpression(Expression Target, string Member, SourcePosition Position) : Expression(Position);

public sealed record UnaryExpression(string Operator, Expression Operand, SourcePosition Position) : Expression(Position);

public sealed record BinaryExpression(string Operator, Expression Left, Expression Right, SourcePosition Position) : Expression(Position)
{
    public SourcePosition OperatorPosition { get; init; }
}

public sealed record ConditionalExpression(Expression Condition, Expression WhenTrue, Expression WhenFalse, SourcePosition Position) : Expression(Position);

public sealed record ListExpression(IReadOnlyList<Expression> Items, SourcePosition Position) : Expression(Position);

// typeof(float3): a type, the value of a type member.
public sealed record TypeOfExpression(TypeName Type, SourcePosition Position) : Expression(Position);

// `{ A = 1; B = @x }` sets structure members, and `{ Hips: @hips }` sets dictionary entries.
public sealed record BlockExpression(IReadOnlyList<BlockEntry> Entries, SourcePosition Position) : Expression(Position);

// Key is a NameExpression for a member (written '='), any key value for a dictionary (':').
public sealed record BlockEntry(Expression Key, bool IsAssignment, Expression Value, SourcePosition Position);
