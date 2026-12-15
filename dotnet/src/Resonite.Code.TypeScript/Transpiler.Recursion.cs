using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

public static partial class Transpiler
{
    private sealed partial class Session
    {
        /// <summary>A module use is built as a copy of the module's nodes, so a module that uses itself, directly or through
        /// other modules, would be an endless copy. Each use that closes such a cycle is refused.</summary>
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

        // The modules from `from` to `target`, or null when `from` never reaches it.
        private static List<string>? PathBack(string from, string target, Dictionary<string, List<TsIdentifier>> uses, HashSet<string> seen)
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

        private IEnumerable<TsIdentifier> ModuleUses(TsStatement statement) =>
            Expressions(statement).SelectMany(Descendants).OfType<TsCall>()
                .Select(call => call.Callee).OfType<TsIdentifier>().Where(callee => _modules.ContainsKey(callee.Name));

        private static IEnumerable<TsExpression> Expressions(TsStatement statement) => statement switch
        {
            TsBlock block => block.Statements.SelectMany(Expressions),
            TsExpressionStatement expression => [expression.Expression],
            TsVariableStatement variables => variables.Declarators.Select(declarator => declarator.Value).OfType<TsExpression>(),
            TsIf branch => new[] { branch.Condition }.Concat(Expressions(branch.Then)).Concat(branch.Else is null ? [] : Expressions(branch.Else)),
            TsFor loop => (loop.Initializer is null ? [] : Expressions(loop.Initializer))
                .Concat(new[] { loop.Condition, loop.Update }.OfType<TsExpression>()).Concat(Expressions(loop.Body)),
            TsReturn { Value: { } value } => [value],
            _ => [],
        };

        private static IEnumerable<TsExpression> Descendants(TsExpression expression)
        {
            yield return expression;
            IEnumerable<TsExpression> children = expression switch
            {
                TsUnary unary => [unary.Operand],
                TsBinary binary => [binary.Left, binary.Right],
                TsAssignment assignment => [assignment.Target, assignment.Value],
                TsConditional conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
                TsCall call => call.Arguments.Prepend(call.Callee),
                TsNew construction => construction.Arguments ?? [],
                TsMember member => [member.Target],
                TsIndex index => [index.Target, index.Key],
                TsParenthesized parenthesized => [parenthesized.Inner],
                TsArray array => array.Items,
                TsObject literal => literal.Properties.SelectMany(property => new[] { property.ComputedKey, property.Value }).OfType<TsExpression>(),
                TsFunctionExpression function => function.Body is not null ? Expressions(function.Body) : function.ExpressionBody is null ? [] : [function.ExpressionBody],
                TsAs cast => [cast.Value],
                TsSpread spread => [spread.Value],
                TsTypeOf typeOf => [typeOf.Operand],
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
