namespace Resonite.Code.Syntax;

/// <summary>A top-level ui block: its canvas and style sheets, the way UIX specs write them.</summary>
public sealed record UiDeclaration(string Name, string? Preset, IReadOnlyList<UiStyleSheet> Styles, IReadOnlyList<UiElement> Roots, SourcePosition Position);

public sealed record UiStyleSheet(string Name, IReadOnlyList<UiProp> Entries, SourcePosition Position);

public sealed record UiProp(string Name, Expression Value, SourcePosition Position);

/// <summary>Either a sheet name or an inline block of style keys.</summary>
public sealed record UiStyleRef(string? SheetName, IReadOnlyList<UiProp>? Inline, SourcePosition Position);

public sealed record UiBind(Expression Target, SourcePosition Position);

/// <summary>One press line: its verb, the field it names, the value or tag, and an options block.</summary>
public sealed record UiPress(string Verb, ReferenceExpression? Target, Expression? Value, BlockExpression? Options, SourcePosition Position);

public sealed record UiElement(string Type, string? Id, UiStyleRef? Style, IReadOnlyList<UiProp> Props, UiBind? Bind, IReadOnlyList<UiPress> Presses,
    IReadOnlyList<UiElement> Children, SourcePosition Position);
