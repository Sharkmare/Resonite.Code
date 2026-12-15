namespace Resonite.Code.TypeScript.Syntax;

// The syntax tree of the TypeScript the parser reads. It holds more than the subset: a loop, a try or a class is parsed
// so the transpiler can refuse it by name at its place, instead of the parser stopping at the first token it does not
// translate.

public sealed record TsProgram(IReadOnlyList<TsStatement> Statements);

/// <summary>A type annotation: a name with type arguments, an object type of named members, a union, or an array.</summary>
public abstract record TsType(TsPosition Position);

public sealed record TsNamedType(string Name, IReadOnlyList<TsType> Arguments, TsPosition Position) : TsType(Position);

public sealed record TsObjectType(IReadOnlyList<TsTypeMember> Members, TsPosition Position) : TsType(Position);

public sealed record TsTypeMember(string Name, TsType Type, TsPosition Position);

public sealed record TsUnionType(IReadOnlyList<TsType> Options, TsPosition Position) : TsType(Position);

public sealed record TsArrayType(TsType Element, TsPosition Position) : TsType(Position);

/// <summary>A type the subset does not write: a function type, a literal type, a tuple. Construct names it.</summary>
public sealed record TsUnsupportedType(string Construct, TsPosition Position) : TsType(Position);

public sealed record TsParameter(string Name, TsType? Type, TsExpression? Default, bool Optional, bool Rest, TsPosition Position);

public abstract record TsStatement(TsPosition Position)
{
    public IReadOnlyList<string> Comments { get; init; } = [];
}

public sealed record TsDeclarator(string? Name, TsType? Type, TsExpression? Value, TsPosition Position, string? Pattern = null);

/// <summary>`const`, `let` or `var`, with one or more declarators. Pattern on a declarator names a destructuring form.</summary>
public sealed record TsVariableStatement(string Kind, IReadOnlyList<TsDeclarator> Declarators, bool Exported, TsPosition Position) : TsStatement(Position);

public sealed record TsFunctionDeclaration(string Name, IReadOnlyList<TsParameter> Parameters, TsType? ReturnType, TsBlock Body, bool Async,
    bool Generator, bool HasTypeParameters, bool Exported, TsPosition Position) : TsStatement(Position);

public sealed record TsExpressionStatement(TsExpression Expression, TsPosition Position) : TsStatement(Position);

public sealed record TsBlock(IReadOnlyList<TsStatement> Statements, TsPosition Position) : TsStatement(Position);

public sealed record TsIf(TsExpression Condition, TsStatement Then, TsStatement? Else, TsPosition Position) : TsStatement(Position);

/// <summary>A C-style for loop. The transpiler takes only the counted form; anything else is an unbounded loop.</summary>
public sealed record TsFor(TsStatement? Initializer, TsExpression? Condition, TsExpression? Update, TsStatement Body, TsPosition Position) : TsStatement(Position);

public sealed record TsReturn(TsExpression? Value, TsPosition Position) : TsStatement(Position);

public sealed record TsImport(TsPosition Position) : TsStatement(Position);

public sealed record TsEmpty(TsPosition Position) : TsStatement(Position);

/// <summary>A statement parsed only to be refused: Code is the refusal, Construct what it is (`while`, `try`, `class`).</summary>
public sealed record TsRefusedStatement(string Code, string Construct, TsPosition Position) : TsStatement(Position);

public abstract record TsExpression(TsPosition Position);

public sealed record TsIdentifier(string Name, TsPosition Position) : TsExpression(Position);

/// <summary>A number as written; the transpiler normalises the forms .rcode does not read (hex, separators).</summary>
public sealed record TsNumber(string Text, TsPosition Position) : TsExpression(Position);

public sealed record TsString(string Value, TsPosition Position) : TsExpression(Position);

public sealed record TsKeywordLiteral(string Word, TsPosition Position) : TsExpression(Position);

public sealed record TsUnary(string Operator, TsExpression Operand, bool Prefix, TsPosition Position) : TsExpression(Position);

public sealed record TsBinary(string Operator, TsExpression Left, TsExpression Right, TsPosition Position) : TsExpression(Position);

public sealed record TsAssignment(string Operator, TsExpression Target, TsExpression Value, TsPosition Position) : TsExpression(Position);

public sealed record TsConditional(TsExpression Condition, TsExpression WhenTrue, TsExpression WhenFalse, TsPosition Position) : TsExpression(Position);

public sealed record TsCall(TsExpression Callee, IReadOnlyList<TsType> TypeArguments, IReadOnlyList<TsExpression> Arguments, bool Optional, TsPosition Position) : TsExpression(Position);

public sealed record TsNew(TsExpression Callee, IReadOnlyList<TsType> TypeArguments, IReadOnlyList<TsExpression>? Arguments, TsPosition Position) : TsExpression(Position);

/// <summary>`ValueField&lt;int&gt;` read as a value: a generic type named in an argument or after typeof.</summary>
public sealed record TsInstantiation(TsExpression Target, IReadOnlyList<TsType> TypeArguments, TsPosition Position) : TsExpression(Position);

public sealed record TsMember(TsExpression Target, string Name, bool Optional, TsPosition Position) : TsExpression(Position);

public sealed record TsIndex(TsExpression Target, TsExpression Key, TsPosition Position) : TsExpression(Position);

public sealed record TsParenthesized(TsExpression Inner, TsPosition Position) : TsExpression(Position);

public sealed record TsArray(IReadOnlyList<TsExpression> Items, TsPosition Position) : TsExpression(Position);

public enum TsPropertyKind
{
    Value,
    Shorthand,
    Computed,
    Spread,
    Method,
}

public sealed record TsProperty(TsPropertyKind Kind, string? Key, TsExpression? ComputedKey, TsExpression? Value, TsPosition Position);

public sealed record TsObject(IReadOnlyList<TsProperty> Properties, TsPosition Position) : TsExpression(Position);

/// <summary>An arrow or a function expression. Body is a block, or ExpressionBody for `() => value`.</summary>
public sealed record TsFunctionExpression(IReadOnlyList<TsParameter> Parameters, TsBlock? Body, TsExpression? ExpressionBody, bool Arrow, bool Async,
    TsPosition Position) : TsExpression(Position);

public sealed record TsTypeOf(TsExpression Operand, TsPosition Position) : TsExpression(Position);

/// <summary>`value as Type`.</summary>
public sealed record TsAs(TsExpression Value, TsType Type, TsPosition Position) : TsExpression(Position);

public sealed record TsSpread(TsExpression Value, TsPosition Position) : TsExpression(Position);

public sealed record TsTemplate(string Value, bool HasSubstitution, TsPosition Position) : TsExpression(Position);

/// <summary>An expression parsed only to be refused (`this`, `await`, a class expression).</summary>
public sealed record TsRefusedExpression(string Code, string Construct, TsPosition Position) : TsExpression(Position);
