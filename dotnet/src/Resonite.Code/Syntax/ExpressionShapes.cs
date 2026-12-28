namespace Resonite.Code.Syntax;

internal static class ExpressionShapes
{
    // A unary operator's port is null: it is whatever the resolved node calls its only input.
    public static List<(string? Port, Expression Operand)>? Operands(this Expression expression) => expression switch
    {
        BinaryExpression binary => [("A", binary.Left), ("B", binary.Right)],
        UnaryExpression unary => [(null, unary.Operand)],
        ConditionalExpression conditional => [("Condition", conditional.Condition), ("OnTrue", conditional.WhenTrue), ("OnFalse", conditional.WhenFalse)],
        _ => null,
    };

    public static string ConstructedType(this CallExpression call) => call.Type.Name == "euler" ? "floatQ" : call.Type.Name;
}
