using Resonite.Code.Syntax;

namespace Resonite.Code.Scripting;

public static partial class ScriptTranspiler
{
    private enum ExpressionMode
    {
        Value,
        Graph,
    }

    private enum NameKind
    {
        Value,

        // The one kind a TypeScript assignment may write: Resonite Code writes only stores.
        Store,

        LoopIndex,
    }

    // Names are graph-wide, so one when block can fire a node named in another.
    private sealed record Scope(ObjectBuild? Object, bool IsModule)
    {
        public ExpressionMode Mode { get; init; } = ExpressionMode.Graph;

        public Dictionary<string, (NameKind Kind, string Text)> Names { get; init; } = new(StringComparer.Ordinal);
    }

    private static readonly HashSet<string> GraphStatements = ["runs", "input", "when", "drive", "fire", "emit", "via", "object", "graph"];

    private sealed partial class Session
    {
        private void WriteGraph(GraphEntry graph, ObjectBuild? owner)
        {
            Writer.Comments(graph.Comments, graph.Position);
            Writer.Open("graph " + RcodeLexical.Name(graph.Name) + (graph.Id is null ? "" : " as " + graph.Id), graph.Position);
            var scope = new Scope(owner, false);
            foreach (var statement in graph.Body.Body!.Statements)
                WriteGraphItem(statement, scope);
            Writer.Close(graph.Position);
        }

        private void WriteModule(ScriptFunctionDeclaration function, IReadOnlyList<string> comments)
        {
            if (function.Async || function.Generator || function.HasTypeParameters)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, function.Position,
                    $"the module {function.Name} is {(function.Async ? "async" : function.Generator ? "a generator" : "generic")}, which a module cannot be");
                return;
            }
            if (RcodeLexical.IsKeyword(function.Name))
            {
                Refuse(RefusalCodes.ReservedName, function.Position, $"'{function.Name}' is a Resonite Code keyword and cannot name a module");
                return;
            }

            var scope = new Scope(null, true);
            Writer.Comments(comments, function.Position);
            Writer.Open("module " + function.Name, function.Position);
            foreach (var parameter in function.Parameters)
                WriteModuleInput(parameter, scope);

            var dataOutputs = new List<ScriptTypeMember>();
            if (function.ReturnType is ScriptObjectType outputs)
            {
                foreach (var output in outputs.Members)
                {
                    if (output.Type is ScriptNamedType { Name: "impulse", Arguments.Count: 0 })
                    {
                        if (CheckName(output.Name, output.Position))
                            Writer.Line($"out {output.Name}: impulse", output.Position);
                    }
                    else
                    {
                        dataOutputs.Add(output);
                    }
                }
            }
            else if (function.ReturnType is not null and not ScriptNamedType { Name: "void" })
            {
                Refuse(RefusalCodes.UnsupportedSyntax, function.ReturnType.Position, Words.ReturnTypeUsage);
            }

            var statements = function.Body.Statements;
            ScriptReturn? returned = null;
            for (int index = 0; index < statements.Count; index++)
            {
                if (statements[index] is ScriptReturn returnStatement)
                {
                    if (index != statements.Count - 1)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, returnStatement.Position, "return is the last statement of a module, giving its data outputs");
                        continue;
                    }
                    returned = returnStatement;
                    continue;
                }
                WriteGraphItem(statements[index], scope);
            }
            WriteModuleOutputs(function, dataOutputs, returned, scope);
            Writer.Close(function.Position);
        }

        private void WriteModuleInput(ScriptParameter parameter, Scope scope)
        {
            if (parameter.Rest || parameter.Name.Length == 0)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, parameter.Position, parameter.Rest ? "a rest parameter is not in the subset" : "a destructured parameter is not in the subset");
                return;
            }
            if (!CheckName(parameter.Name, parameter.Position))
                return;
            if (parameter.Type is null)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, parameter.Position, Words.InputNeedsType(parameter.Name));
                return;
            }
            if (parameter.Optional)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, parameter.Position, Words.OptionalInput(parameter.Name));
                return;
            }
            if (parameter.Type is ScriptNamedType { Name: "impulse", Arguments.Count: 0 })
            {
                if (parameter.Default is not null)
                    Refuse(RefusalCodes.UnsupportedSyntax, parameter.Position, "an impulse input has no default");
                Writer.Line($"in {parameter.Name}: impulse", parameter.Position);
                scope.Names[parameter.Name] = (NameKind.Value, parameter.Name);
                return;
            }
            var type = TypeText(parameter.Type);
            if (type is null)
                return;
            var line = $"in {parameter.Name}: {type}";
            if (parameter.Default is ScriptIdentifier { Name: "unwired" })
                line += " = unwired";
            else if (parameter.Default is not null && Expression(parameter.Default, scope) is { } defaultValue)
                line += " = " + defaultValue.Text;
            Writer.Line(line, parameter.Position);
            scope.Names[parameter.Name] = (NameKind.Value, parameter.Name);
        }

        private void WriteModuleOutputs(ScriptFunctionDeclaration function, List<ScriptTypeMember> outputs, ScriptReturn? returned, Scope scope)
        {
            var values = new Dictionary<string, ScriptProperty>(StringComparer.Ordinal);
            if (returned is not null)
            {
                if (returned.Value is not ScriptObject returnedObject)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, returned.Position, Words.ReturnUsage);
                    return;
                }
                foreach (var property in returnedObject.Properties)
                {
                    if (ReadPropertyValue(property) is null)
                        continue;
                    if (!outputs.Any(output => output.Name == property.Key))
                        Refuse(RefusalCodes.UnsupportedSyntax, property.Position, $"{property.Key} is not a data output of {function.Name}'s return type");
                    else
                        values[property.Key!] = property;
                }
            }
            foreach (var output in outputs)
            {
                if (!CheckName(output.Name, output.Position))
                    continue;
                if (!values.TryGetValue(output.Name, out var property))
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, output.Position, $"the data output {output.Name} is given no value in the return statement");
                    continue;
                }
                var type = TypeText(output.Type);
                var value = Expression(property.Value!, scope);
                if (type is not null && value is not null)
                    Writer.Line($"out {output.Name}: {type} = {value.Text}", property.Position);
            }
        }

        private bool CheckName(string name, ScriptPosition position)
        {
            if (!RcodeLexical.IsKeyword(name))
                return true;
            Refuse(RefusalCodes.ReservedName, position, $"'{name}' is a Resonite Code keyword and cannot name a node, input or output; rename it");
            return false;
        }

        private void WriteGraphItem(ScriptStatement statement, Scope scope)
        {
            Writer.Comments(statement.Comments, statement.Position);
            switch (statement)
            {
                case ScriptEmpty or ScriptImport:
                    return;
                case ScriptRefusedStatement refused:
                    RefuseStatement(refused);
                    return;
                case ScriptFunctionDeclaration function:
                    Refuse(RefusalCodes.Closure, function.Position, $"the function {function.Name} inside a graph: ProtoFlux has no value that is a function; a module is declared at the top of the file");
                    return;
                case ScriptVariableStatement variables:
                    foreach (var declarator in variables.Declarators)
                        WriteGraphDeclaration(variables.Kind, declarator, scope);
                    return;
                case ScriptExpressionStatement { Expression: ScriptCall { Callee: ScriptIdentifier callee } call }:
                    switch (callee.Name)
                    {
                        case "runs":
                            if (call.Arguments.Count != 1)
                            {
                                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, "runs takes the user who runs the graph: runs(HostUser())");
                                return;
                            }
                            if (Expression(call.Arguments[0], scope) is { } user)
                                Writer.Line("runs " + user.Text, call.Position);
                            return;
                        case "when":
                            WriteWhen(call, scope);
                            return;
                        case "drive":
                            WriteDrive(call, scope);
                            return;
                    }
                    break;
                case ScriptFor or ScriptIf:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, $"{Describe(statement)} outside a when block: a graph fires nothing but from an event");
                    return;
                case ScriptExpressionStatement { Expression: ScriptAssignment or ScriptUnary { Operator: "++" or "--" } }:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, "a write outside a when block: a value is written when an impulse fires it");
                    return;
            }
            Refuse(RefusalCodes.UnsupportedSyntax, statement.Position,
                Words.GraphBodyHolds);
        }

        private void WriteGraphDeclaration(string kind, ScriptDeclarator declarator, Scope scope)
        {
            if (declarator.Pattern is not null)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, $"{declarator.Pattern} is not in the subset");
                return;
            }
            var name = declarator.Name!;
            if (kind == "var")
            {
                Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, "'var': name a node with const, or a store with let");
                return;
            }
            if (!CheckName(name, declarator.Position))
                return;
            if (declarator.Value is null)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, $"{name} has no value: a name stands for a node");
                return;
            }
            if (declarator.Value is ScriptCall { Callee: ScriptIdentifier { Name: "input" } } input)
            {
                if (input.TypeArguments.Count != 1 || input.Arguments.Count > 1)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, input.Position, Words.InputUsage);
                    return;
                }
                var type = TypeText(input.TypeArguments[0]);
                if (type is null)
                    return;
                var line = $"in {name}: {type}";
                if (input.Arguments.Count == 1)
                {
                    if (input.Arguments[0] is ScriptIdentifier { Name: "unwired" })
                        line += " = unwired";
                    else if (Expression(input.Arguments[0], scope) is { } defaultValue)
                        line += " = " + defaultValue.Text;
                    else
                        return;
                }
                scope.Names[name] = (NameKind.Value, scope.IsModule ? name : "@" + name);
                Writer.Line(line, declarator.Position);
                return;
            }
            var value = Expression(declarator.Value, scope);
            scope.Names[name] = (kind == "let" ? NameKind.Store : NameKind.Value, name);
            if (value is not null)
                Writer.Line($"let {name} = {value.Text}", declarator.Position);
        }

        private void WriteWhen(ScriptCall call, Scope scope)
        {
            if (call.Arguments.Count != 2 || call.Arguments[1] is not ScriptFunctionExpression body)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, Words.WhenUsage);
                return;
            }
            if (!IsBodyFunction(body, "a when block"))
                return;
            var entry = Expression(call.Arguments[0], scope);
            if (entry is null)
                return;
            Writer.Open("when " + entry.Text, call.Position);
            WriteSteps(body.Body!.Statements, scope);
            Writer.Close(call.Position);
        }

        private void WriteDrive(ScriptCall call, Scope scope)
        {
            if (call.Arguments.Count != 2)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, Words.DriveUsage);
                return;
            }
            var target = Expression(call.Arguments[0], scope);
            var value = Expression(call.Arguments[1], scope);
            if (target is null || value is null)
                return;
            if (!target.Text.StartsWith('@'))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Arguments[0].Position, Words.DriveTarget);
                return;
            }
            Writer.Line($"drive {target.Text} = {value.Text}", call.Position);
        }

        private void WriteSteps(IReadOnlyList<ScriptStatement> statements, Scope scope)
        {
            foreach (var statement in statements)
                WriteStep(statement, scope);
        }

        private void WriteStep(ScriptStatement statement, Scope scope)
        {
            Writer.Comments(statement.Comments, statement.Position);
            switch (statement)
            {
                case ScriptEmpty:
                    return;
                case ScriptBlock block:
                    WriteSteps(block.Statements, scope);
                    return;
                case ScriptRefusedStatement refused:
                    RefuseStatement(refused);
                    return;
                case ScriptFunctionDeclaration function:
                    Refuse(RefusalCodes.Closure, function.Position, $"the function {function.Name} inside a graph: ProtoFlux has no value that is a function");
                    return;
                case ScriptIf branch:
                    WriteIf(branch, scope);
                    return;
                case ScriptFor loop:
                    WriteFor(loop, scope);
                    return;
                case ScriptReturn:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, "return inside a when block: a chain ends where its steps end");
                    return;
                case ScriptVariableStatement variables:
                    foreach (var declarator in variables.Declarators)
                    {
                        if (declarator.Pattern is not null || declarator.Name is null || declarator.Value is null || variables.Kind != "const")
                        {
                            Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, Words.StepName);
                            continue;
                        }
                        if (!CheckName(declarator.Name, declarator.Position))
                            continue;
                        scope.Names[declarator.Name] = (NameKind.Value, declarator.Name);
                        WriteNodeStep(declarator.Value, declarator.Name, scope, declarator.Position);
                    }
                    return;
                case ScriptExpressionStatement expressionStatement:
                    WriteExpressionStep(expressionStatement.Expression, scope, statement.Position);
                    return;
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, "this statement is not a step of an impulse chain");
                    return;
            }
        }

        private void WriteExpressionStep(ScriptExpression expression, Scope scope, ScriptPosition position)
        {
            switch (expression)
            {
                case ScriptAssignment assignment:
                    WriteAssignment(assignment, scope);
                    return;
                case ScriptUnary { Operator: "++" or "--" } increment:
                {
                    var target = WriteTarget(increment.Operand, scope);
                    var current = Expression(increment.Operand, scope);
                    if (target is not null && current is not null)
                        Writer.Line($"{target} := {Parenthesize(current, Precedence.Sum)} {increment.Operator[0]} 1", position);
                    return;
                }
                case ScriptCall { Callee: ScriptIdentifier { Name: "fire" } } fire:
                {
                    if (fire.Arguments.Count is < 1 or > 2 || fire.Arguments[0] is not ScriptIdentifier fired
                        || fire.Arguments.Count == 2 && fire.Arguments[1] is not ScriptString)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, fire.Position, Words.FireUsage);
                        return;
                    }
                    var via = "";
                    if (fire.Arguments.Count == 2)
                    {
                        var fireOperation = (ScriptString)fire.Arguments[1];
                        if (!CheckOperation(fireOperation, Words.FireUsage))
                            return;
                        via = " via " + fireOperation.Value;
                    }
                    Writer.Line("fire " + fired.Name + via, position);
                    return;
                }
                case ScriptCall { Callee: ScriptIdentifier { Name: "emit" } } emit:
                    if (emit.Arguments.Count != 1 || emit.Arguments[0] is not ScriptString output)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, emit.Position, "emit takes the name of a module's impulse output: emit(\"Done\")");
                        return;
                    }
                    if (CheckName(output.Value, emit.Position) && Lexer.IsWord(output.Value))
                        Writer.Line("emit " + output.Value, position);
                    else if (Lexer.IsWord(output.Value))
                        return;
                    else
                        Refuse(RefusalCodes.UnsupportedSyntax, emit.Position, $"\"{output.Value}\" cannot name an output");
                    return;
                case ScriptCall:
                    WriteNodeStep(expression, null, scope, position);
                    return;
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, position, "a step of an impulse chain is a node call, a write, if, fire or emit");
                    return;
            }
        }

        private bool CheckOperation(ScriptString operation, string usage)
        {
            var name = operation.Value;
            if (name == "*" || Lexer.IsWord(name) && !RcodeLexical.IsKeyword(name))
                return true;
            Refuse(RcodeLexical.IsKeyword(name) ? RefusalCodes.ReservedName : RefusalCodes.UnsupportedSyntax, operation.Position,
                $"'{name}' cannot name an operation; {usage}");
            return false;
        }

        private void WriteNodeStep(ScriptExpression expression, string? name, Scope scope, ScriptPosition position)
        {
            string? via = null;
            if (expression is ScriptCall { Callee: ScriptIdentifier { Name: "via" } } viaCall)
            {
                if (viaCall.Arguments.Count is < 2 or > 3 || viaCall.Arguments[0] is not ScriptCall inner || viaCall.Arguments[1] is not ScriptString operation)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, viaCall.Position, Words.ViaUsage);
                    return;
                }
                if (!CheckOperation(operation, Words.ViaUsage))
                    return;
                via = operation.Value;
                if (viaCall.Arguments.Count == 3)
                    inner = inner with { Arguments = [.. inner.Arguments.Count == 0 ? [new ScriptObject([], inner.Position)] : inner.Arguments.Take(1), viaCall.Arguments[2]] };
                expression = inner;
            }
            if (expression is not ScriptCall { Callee: ScriptIdentifier callee } call || GraphStatements.Contains(callee.Name))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.NamedStep);
                return;
            }

            ScriptObject? outputs = null;
            var inputs = call;
            if (call.Arguments.Count == 2)
            {
                outputs = call.Arguments[1] as ScriptObject;
                if (outputs is null)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, call.Arguments[1].Position, Words.OutputBlocksUsage);
                    return;
                }
                inputs = call with { Arguments = [call.Arguments[0]] };
            }
            var rendered = Expression(inputs, scope);
            if (rendered is null)
                return;
            var header = rendered.Text + (via is null ? "" : " via " + via) + (name is null ? "" : " as " + name);
            if (outputs is null || outputs.Properties.Count == 0)
            {
                Writer.Line(header, position);
                return;
            }
            Writer.Open(header, position);
            foreach (var property in outputs.Properties)
            {
                if (ReadPropertyValue(property) is not { } block)
                    continue;
                if (block is not ScriptFunctionExpression function || !IsBodyFunction(function, $"the output block {property.Key}"))
                {
                    if (block is not ScriptFunctionExpression)
                        Refuse(RefusalCodes.UnsupportedSyntax, block.Position, Words.OutputBlockUsage(property.Key!));
                    continue;
                }
                Writer.Open(property.Key!, property.Position);
                WriteSteps(function.Body!.Statements, scope);
                Writer.Close(property.Position);
            }
            Writer.Close(position);
        }

        private void WriteIf(ScriptIf branch, Scope scope)
        {
            var condition = Expression(branch.Condition, scope);
            if (condition is null)
                return;
            Writer.Open("if " + condition.Text, branch.Position);
            WriteSteps(StatementsOf(branch.Then), scope);
            var current = branch;
            while (current.Else is ScriptIf elseIf)
            {
                var elseCondition = Expression(elseIf.Condition, scope);
                if (elseCondition is null)
                    return;
                Writer.Reopen("} else if " + elseCondition.Text, elseIf.Position);
                WriteSteps(StatementsOf(elseIf.Then), scope);
                current = elseIf;
            }
            if (current.Else is not null)
            {
                Writer.Reopen("} else", current.Else.Position);
                WriteSteps(StatementsOf(current.Else), scope);
            }
            Writer.Close(branch.Position);
        }

        private static IReadOnlyList<ScriptStatement> StatementsOf(ScriptStatement statement) => statement is ScriptBlock block ? block.Statements : [statement];

        // A For node is named after its index, so a reused index is the checker's name-twice.
        private void WriteFor(ScriptFor loop, Scope scope)
        {
            var index = CountedLoopIndex(loop);
            if (index is null)
            {
                Refuse(RefusalCodes.UnboundedLoop, loop.Position,
                    Words.ForUsage);
                return;
            }
            var count = Expression(((ScriptBinary)loop.Condition!).Right, scope);
            if (count is null)
                return;
            if (!CheckName(index, loop.Position))
                return;
            var previous = scope.Names.TryGetValue(index, out var shadowed) ? shadowed : ((NameKind, string)?)null;
            scope.Names[index] = (NameKind.LoopIndex, index + ".Iteration");
            Writer.Open($"For(Count = {count.Text}) as {index}", loop.Position);
            Writer.Open("LoopIteration", loop.Body.Position);
            WriteSteps(StatementsOf(loop.Body), scope);
            Writer.Close(loop.Body.Position);
            Writer.Close(loop.Position);
            if (previous is { } restore)
                scope.Names[index] = restore;
            else
                scope.Names.Remove(index);
        }

        private static string? CountedLoopIndex(ScriptFor loop)
        {
            if (loop.Initializer is not ScriptVariableStatement { Kind: "let", Declarators: [{ Name: { } index, Value: ScriptNumber { Text: "0" } }] })
                return null;
            if (loop.Condition is not ScriptBinary { Operator: "<", Left: ScriptIdentifier conditionIndex } || conditionIndex.Name != index)
                return null;
            bool counts = loop.Update switch
            {
                ScriptUnary { Operator: "++", Operand: ScriptIdentifier incremented } => incremented.Name == index,
                ScriptAssignment { Operator: "+=", Target: ScriptIdentifier incremented, Value: ScriptNumber { Text: "1" } } => incremented.Name == index,
                _ => false,
            };
            if (!counts || WritesName(loop.Body, index))
                return null;
            return index;
        }

        private static bool WritesName(ScriptStatement statement, string name) => statement switch
        {
            ScriptBlock block => block.Statements.Any(inner => WritesName(inner, name)),
            ScriptIf branch => WritesName(branch.Then, name) || branch.Else is not null && WritesName(branch.Else, name),
            ScriptExpressionStatement { Expression: ScriptAssignment { Target: ScriptIdentifier target } } => target.Name == name,
            ScriptExpressionStatement { Expression: ScriptUnary { Operator: "++" or "--", Operand: ScriptIdentifier target } } => target.Name == name,
            _ => false,
        };

        private void WriteAssignment(ScriptAssignment assignment, Scope scope)
        {
            var target = WriteTarget(assignment.Target, scope);
            var value = Expression(assignment.Value, scope);
            if (target is null || value is null)
                return;
            if (assignment.Operator == "=")
            {
                Writer.Line($"{target} := {value.Text}", assignment.Position);
                return;
            }
            var op = assignment.Operator[..^1];
            if (!BinaryOperators.TryGetValue(op, out var level))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, assignment.Position, $"the {assignment.Operator} assignment has no ProtoFlux operator");
                return;
            }
            var current = Expression(assignment.Target, scope);
            if (current is null)
                return;
            var combined = Operation(current, level, value, op, assignment.Position, assignment.Target, assignment.Value);
            Writer.Line($"{target} := {combined.Text}", assignment.Position);
        }

        private string? WriteTarget(ScriptExpression target, Scope scope)
        {
            switch (target)
            {
                case ScriptIdentifier identifier when scope.Names.TryGetValue(identifier.Name, out var bound):
                    if (bound.Kind is NameKind.Store)
                        return identifier.Name;
                    Refuse(RefusalCodes.UnsupportedSyntax, identifier.Position,
                        bound.Kind == NameKind.LoopIndex ? $"the loop index {identifier.Name} is the For node's count, which a step cannot write"
                            : Words.ConstWrite(identifier.Name));
                    return null;
                case ScriptIndex or ScriptAs or ScriptMember or ScriptIdentifier or ScriptParenthesized:
                {
                    var rendered = Expression(target, scope);
                    return rendered?.Text;
                }
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, target.Position, Words.WriteTargetUsage);
                    return null;
            }
        }
    }
}
