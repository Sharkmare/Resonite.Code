
namespace Resonite.Code.Scripting;

public static partial class ScriptTranspiler
{
    private sealed partial class Session
    {
        private void CheckRecursion()
        {
            var uses = _modules.ToDictionary(module => module.Key,
                module => ModuleUses(module.Value.Body).ToList(), StringComparer.Ordinal);
            foreach (var (name, calls) in uses)
            {
                foreach (var call in calls)
                {
                    var path = PathBack(call.Name, name, uses, []);
                    if (path is null)
                        continue;
                    var cycle = string.Join(" -> ", new[] { name }.Concat(path));
                    Refuse(RefusalCodes.Recursion, call.Position,
                        $"{name} reaches itself ({cycle}): a module use is a copy of its nodes, so a module cannot use itself");
                }
            }
        }

        private static List<string>? PathBack(string from, string target, Dictionary<string, List<ScriptIdentifier>> uses, HashSet<string> seen)
        {
            if (from == target)
                return [from];
            if (!seen.Add(from) || !uses.TryGetValue(from, out var calls))
                return null;
            foreach (var call in calls)
            {
                var rest = PathBack(call.Name, target, uses, seen);
                if (rest is not null)
                    return [from, .. rest];
            }
            return null;
        }

        private IEnumerable<ScriptIdentifier> ModuleUses(ScriptStatement statement) =>
            Expressions(statement).SelectMany(Descendants).OfType<ScriptCall>()
                .Select(call => call.Callee).OfType<ScriptIdentifier>().Where(callee => _modules.ContainsKey(callee.Name));

        private static IEnumerable<ScriptExpression> Expressions(ScriptStatement statement) => statement switch
        {
            ScriptBlock block => block.Statements.SelectMany(Expressions),
            ScriptExpressionStatement expression => [expression.Expression],
            ScriptVariableStatement variables => variables.Declarators.Select(declarator => declarator.Value).OfType<ScriptExpression>(),
            ScriptIf branch => new[] { branch.Condition }.Concat(Expressions(branch.Then)).Concat(branch.Else is null ? [] : Expressions(branch.Else)),
            ScriptFor loop => (loop.Initializer is null ? [] : Expressions(loop.Initializer))
                .Concat(new[] { loop.Condition, loop.Update }.OfType<ScriptExpression>()).Concat(Expressions(loop.Body)),
            ScriptReturn { Value: { } value } => [value],
            _ => [],
        };

        private static IEnumerable<ScriptExpression> Descendants(ScriptExpression expression)
        {
            yield return expression;
            IEnumerable<ScriptExpression> children = expression switch
            {
                ScriptUnary unary => [unary.Operand],
                ScriptBinary binary => [binary.Left, binary.Right],
                ScriptAssignment assignment => [assignment.Target, assignment.Value],
                ScriptConditional conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
                ScriptCall call => call.Arguments.Prepend(call.Callee),
                ScriptNew construction => construction.Arguments ?? [],
                ScriptMember member => [member.Target],
                ScriptIndex index => [index.Target, index.Key],
                ScriptParenthesized parenthesized => [parenthesized.Inner],
                ScriptArray array => array.Items,
                ScriptObject literal => literal.Properties.SelectMany(property => new[] { property.ComputedKey, property.Value }).OfType<ScriptExpression>(),
                ScriptFunctionExpression function => function.Body is not null ? Expressions(function.Body) : function.ExpressionBody is null ? [] : [function.ExpressionBody],
                ScriptAs cast => [cast.Value],
                ScriptSpread spread => [spread.Value],
                ScriptTypeOf typeOf => [typeOf.Operand],
                _ => [],
            };
            foreach (var child in children)
            {
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }
    }
}
