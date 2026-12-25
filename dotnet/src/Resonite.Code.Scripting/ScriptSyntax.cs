namespace Resonite.Code.Scripting;

public readonly record struct ScriptPosition(int Line, int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}

public sealed class ScriptSyntaxException(ScriptPosition position, string message) : Exception(message)
{
    public ScriptPosition Position { get; } = position;
}

public sealed record ScriptProgram(IReadOnlyList<ScriptStatement> Statements);

public abstract record ScriptType(ScriptPosition Position);

public sealed record ScriptNamedType(string Name, IReadOnlyList<ScriptType> Arguments, ScriptPosition Position) : ScriptType(Position);

public sealed record ScriptObjectType(IReadOnlyList<ScriptTypeMember> Members, ScriptPosition Position) : ScriptType(Position);

public sealed record ScriptTypeMember(string Name, ScriptType Type, ScriptPosition Position);

public sealed record ScriptUnionType(IReadOnlyList<ScriptType> Options, ScriptPosition Position) : ScriptType(Position);

public sealed record ScriptArrayType(ScriptType Element, ScriptPosition Position) : ScriptType(Position);

public sealed record ScriptUnsupportedType(string Construct, ScriptPosition Position) : ScriptType(Position);

public sealed record ScriptParameter(string Name, ScriptType? Type, ScriptExpression? Default, bool Optional, bool Rest, ScriptPosition Position);

public abstract record ScriptStatement(ScriptPosition Position)
{
    public IReadOnlyList<string> Comments { get; init; } = [];
}

public sealed record ScriptDeclarator(string? Name, ScriptType? Type, ScriptExpression? Value, ScriptPosition Position, string? Pattern = null);

public sealed record ScriptVariableStatement(string Kind, IReadOnlyList<ScriptDeclarator> Declarators, bool Exported, ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptFunctionDeclaration(string Name, IReadOnlyList<ScriptParameter> Parameters, ScriptType? ReturnType, ScriptBlock Body, bool Async,
    bool Generator, bool HasTypeParameters, bool Exported, ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptExpressionStatement(ScriptExpression Expression, ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptBlock(IReadOnlyList<ScriptStatement> Statements, ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptIf(ScriptExpression Condition, ScriptStatement Then, ScriptStatement? Else, ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptFor(ScriptStatement? Initializer, ScriptExpression? Condition, ScriptExpression? Update, ScriptStatement Body, ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptReturn(ScriptExpression? Value, ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptImport(ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptEmpty(ScriptPosition Position) : ScriptStatement(Position);

public sealed record ScriptRefusedStatement(string Code, string Construct, ScriptPosition Position) : ScriptStatement(Position);

public abstract record ScriptExpression(ScriptPosition Position);

public sealed record ScriptIdentifier(string Name, ScriptPosition Position) : ScriptExpression(Position);

// Kept as written: the transpiler converts the forms .rcode does not read (hex, separators).
public sealed record ScriptNumber(string Text, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptString(string Value, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptKeywordLiteral(string Word, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptUnary(string Operator, ScriptExpression Operand, bool Prefix, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptBinary(string Operator, ScriptExpression Left, ScriptExpression Right, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptAssignment(string Operator, ScriptExpression Target, ScriptExpression Value, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptConditional(ScriptExpression Condition, ScriptExpression WhenTrue, ScriptExpression WhenFalse, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptCall(ScriptExpression Callee, IReadOnlyList<ScriptType> TypeArguments, IReadOnlyList<ScriptExpression> Arguments, bool Optional, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptNew(ScriptExpression Callee, IReadOnlyList<ScriptType> TypeArguments, IReadOnlyList<ScriptExpression>? Arguments, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptInstantiation(ScriptExpression Target, IReadOnlyList<ScriptType> TypeArguments, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptMember(ScriptExpression Target, string Name, bool Optional, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptIndex(ScriptExpression Target, ScriptExpression Key, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptParenthesized(ScriptExpression Inner, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptArray(IReadOnlyList<ScriptExpression> Items, ScriptPosition Position) : ScriptExpression(Position);

public enum ScriptPropertyKind
{
    Value,
    Shorthand,
    Computed,
    Spread,
    Method,
}

public sealed record ScriptProperty(ScriptPropertyKind Kind, string? Key, ScriptExpression? ComputedKey, ScriptExpression? Value, ScriptPosition Position);

public sealed record ScriptObject(IReadOnlyList<ScriptProperty> Properties, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptFunctionExpression(IReadOnlyList<ScriptParameter> Parameters, ScriptBlock? Body, ScriptExpression? ExpressionBody, bool Arrow, bool Async,
    ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptTypeOf(ScriptExpression Operand, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptAs(ScriptExpression Value, ScriptType Type, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptSpread(ScriptExpression Value, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptTemplate(string Value, bool HasSubstitution, ScriptPosition Position) : ScriptExpression(Position);

public sealed record ScriptRefusedExpression(string Code, string Construct, ScriptPosition Position) : ScriptExpression(Position);
