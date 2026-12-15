using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

public static partial class Transpiler
{
    private enum ExpressionMode
    {
        Value,
        Graph,
    }

    private enum NameKind
    {
        // let/const of a node: read by name.
        Node,

        // A `let` binding: read by name, and the one kind a TypeScript assignment may target (a store).
        Store,

        // input<T>() of a graph: read as @name.
        GraphInput,

        // A module parameter: read by name.
        ModuleInput,

        // The index of a counted for loop: read as the For node's Iteration.
        LoopIndex,
    }

    /// <summary>What a name means where an expression stands. Names of a graph are graph-wide, as in Resonite Code, so a
    /// node named inside one when block can be fired from another.</summary>
    private sealed record Scope(ObjectBuild? Object, bool IsModule)
    {
        public ExpressionMode Mode { get; init; } = ExpressionMode.Graph;

        public Dictionary<string, (NameKind Kind, string Text)> Names { get; init; } = new(StringComparer.Ordinal);
    }

    // The words of the subset's own statements, which no node may be called in their place.
    private static readonly HashSet<string> GraphStatements = ["runs", "input", "when", "drive", "fire", "emit", "via", "object", "graph"];

    private sealed partial class Session
    {
        private void WriteGraph(GraphEntry graph, ObjectBuild? owner)
        {
            Writer.Comments(graph.Comments, graph.Position);
            Writer.Open("graph " + RcodeLexical.Name(graph.Name) + (graph.Id is null ? "" : " as " + graph.Id), graph.Position);
            var scope = new Scope(owner, false);
            foreach (var statement in graph.Body.Body!.Statements)
                WriteGraphItem(statement, scope, null);
            Writer.Close(graph.Position);
        }

        private void WriteModule(TsFunctionDeclaration function, IReadOnlyList<string> comments)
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

            var dataOutputs = new List<TsTypeMember>();
            if (function.ReturnType is TsObjectType outputs)
            {
                foreach (var output in outputs.Members)
                {
                    if (output.Type is TsNamedType { Name: "impulse", Arguments.Count: 0 })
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
            else if (function.ReturnType is not null and not TsNamedType { Name: "void" })
            {
                Refuse(RefusalCodes.UnsupportedSyntax, function.ReturnType.Position, "a module's return type lists its outputs: { snapped: float; Done: impulse }");
            }

            var statements = function.Body.Statements;
            TsReturn? returned = null;
            for (int index = 0; index < statements.Count; index++)
            {
                if (statements[index] is TsReturn returnStatement)
                {
                    if (index != statements.Count - 1)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, returnStatement.Position, "return is the last statement of a module, giving its data outputs");
                        continue;
                    }
                    returned = returnStatement;
                    continue;
                }
                WriteGraphItem(statements[index], scope, null);
            }
            WriteModuleOutputs(function, dataOutputs, returned, scope);
            Writer.Close(function.Position);
        }

        private void WriteModuleInput(TsParameter parameter, Scope scope)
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
                Refuse(RefusalCodes.UnsupportedSyntax, parameter.Position, $"the module input {parameter.Name} needs a type: {parameter.Name}: float");
                return;
            }
            if (parameter.Optional)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, parameter.Position, $"an optional input is written with its default: {parameter.Name}: T = value, or = unwired");
                return;
            }
            if (parameter.Type is TsNamedType { Name: "impulse", Arguments.Count: 0 })
            {
                if (parameter.Default is not null)
                    Refuse(RefusalCodes.UnsupportedSyntax, parameter.Position, "an impulse input has no default");
                Writer.Line($"in {parameter.Name}: impulse", parameter.Position);
                scope.Names[parameter.Name] = (NameKind.ModuleInput, parameter.Name);
                return;
            }
            var type = TypeText(parameter.Type);
            if (type is null)
                return;
            var line = $"in {parameter.Name}: {type}";
            if (parameter.Default is TsIdentifier { Name: "unwired" })
                line += " = unwired";
            else if (parameter.Default is not null && Expression(parameter.Default, scope) is { } defaultValue)
                line += " = " + defaultValue.Text;
            Writer.Line(line, parameter.Position);
            scope.Names[parameter.Name] = (NameKind.ModuleInput, parameter.Name);
        }

        private void WriteModuleOutputs(TsFunctionDeclaration function, List<TsTypeMember> outputs, TsReturn? returned, Scope scope)
        {
            var values = new Dictionary<string, TsProperty>(StringComparer.Ordinal);
            if (returned is not null)
            {
                if (returned.Value is not TsObject returnedObject)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, returned.Position, "a module returns an object of its data outputs: return { snapped: value }");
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

        private bool CheckName(string name, TsPosition position)
        {
            if (!RcodeLexical.IsKeyword(name))
                return true;
            Refuse(RefusalCodes.ReservedName, position, $"'{name}' is a Resonite Code keyword and cannot name a node, input or output; rename it");
            return false;
        }

        private void WriteGraphItem(TsStatement statement, Scope scope, string? unused)
        {
            _ = unused;
            Writer.Comments(statement.Comments, statement.Position);
            switch (statement)
            {
                case TsEmpty or TsImport:
                    return;
                case TsRefusedStatement refused:
                    RefuseStatement(refused);
                    return;
                case TsFunctionDeclaration function:
                    Refuse(RefusalCodes.Closure, function.Position, $"the function {function.Name} inside a graph: ProtoFlux has no value that is a function; a module is declared at the top of the file");
                    return;
                case TsVariableStatement variables:
                    foreach (var declarator in variables.Declarators)
                        WriteGraphDeclaration(variables.Kind, declarator, scope);
                    return;
                case TsExpressionStatement { Expression: TsCall { Callee: TsIdentifier callee } call }:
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
                case TsFor or TsIf:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, $"{Describe(statement)} outside a when block: a graph fires nothing but from an event");
                    return;
                case TsExpressionStatement { Expression: TsAssignment or TsUnary { Operator: "++" or "--" } }:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, "a write outside a when block: a value is written when an impulse fires it");
                    return;
            }
            Refuse(RefusalCodes.UnsupportedSyntax, statement.Position,
                "a graph body holds runs(...), input<T>(), const and let nodes, when(...) and drive(...)");
        }

        private void WriteGraphDeclaration(string kind, TsDeclarator declarator, Scope scope)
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
            if (declarator.Value is TsCall { Callee: TsIdentifier { Name: "input" } } input)
            {
                if (input.TypeArguments.Count != 1 || input.Arguments.Count > 1)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, input.Position, "input takes its type and an optional default: input<User>()");
                    return;
                }
                var type = TypeText(input.TypeArguments[0]);
                if (type is null)
                    return;
                var line = $"in {name}: {type}";
                if (input.Arguments.Count == 1)
                {
                    if (input.Arguments[0] is TsIdentifier { Name: "unwired" })
                        line += " = unwired";
                    else if (Expression(input.Arguments[0], scope) is { } defaultValue)
                        line += " = " + defaultValue.Text;
                    else
                        return;
                }
                scope.Names[name] = (scope.IsModule ? NameKind.ModuleInput : NameKind.GraphInput, scope.IsModule ? name : "@" + name);
                Writer.Line(line, declarator.Position);
                return;
            }
            var value = Expression(declarator.Value, scope);
            scope.Names[name] = (kind == "let" ? NameKind.Store : NameKind.Node, name);
            if (value is not null)
                Writer.Line($"let {name} = {value.Text}", declarator.Position);
        }

        private void WriteWhen(TsCall call, Scope scope)
        {
            if (call.Arguments.Count != 2 || call.Arguments[1] is not TsFunctionExpression body)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, "when takes an impulse output and a block: when(ButtonEvents({ Button: press }).Pressed, () => { ... })");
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

        private void WriteDrive(TsCall call, Scope scope)
        {
            if (call.Arguments.Count != 2)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, "drive takes the field and its value: drive(panel.Position, value)");
                return;
            }
            var target = Expression(call.Arguments[0], scope);
            var value = Expression(call.Arguments[1], scope);
            if (target is null || value is null)
                return;
            if (!target.Text.StartsWith('@'))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Arguments[0].Position, "drive's first argument is a field of the object: panel.Position");
                return;
            }
            Writer.Line($"drive {target.Text} = {value.Text}", call.Position);
        }

        // Steps

        private void WriteSteps(IReadOnlyList<TsStatement> statements, Scope scope)
        {
            foreach (var statement in statements)
                WriteStep(statement, scope);
        }

        private void WriteStep(TsStatement statement, Scope scope)
        {
            Writer.Comments(statement.Comments, statement.Position);
            switch (statement)
            {
                case TsEmpty:
                    return;
                case TsBlock block:
                    WriteSteps(block.Statements, scope);
                    return;
                case TsRefusedStatement refused:
                    RefuseStatement(refused);
                    return;
                case TsFunctionDeclaration function:
                    Refuse(RefusalCodes.Closure, function.Position, $"the function {function.Name} inside a graph: ProtoFlux has no value that is a function");
                    return;
                case TsIf branch:
                    WriteIf(branch, scope);
                    return;
                case TsFor loop:
                    WriteFor(loop, scope);
                    return;
                case TsReturn:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, "return inside a when block: a chain ends where its steps end");
                    return;
                case TsVariableStatement variables:
                    foreach (var declarator in variables.Declarators)
                    {
                        if (declarator.Pattern is not null || declarator.Name is null || declarator.Value is null || variables.Kind != "const")
                        {
                            Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, "a name inside a when block names the node it fires: const wait = StartAsyncTask(...)");
                            continue;
                        }
                        if (!CheckName(declarator.Name, declarator.Position))
                            continue;
                        scope.Names[declarator.Name] = (NameKind.Node, declarator.Name);
                        WriteNodeStep(declarator.Value, declarator.Name, scope, declarator.Position);
                    }
                    return;
                case TsExpressionStatement expressionStatement:
                    WriteExpressionStep(expressionStatement.Expression, scope, statement.Position);
                    return;
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, "this statement is not a step of an impulse chain");
                    return;
            }
        }

        private void WriteExpressionStep(TsExpression expression, Scope scope, TsPosition position)
        {
            switch (expression)
            {
                case TsAssignment assignment:
                    WriteAssignment(assignment, scope);
                    return;
                case TsUnary { Operator: "++" or "--" } increment:
                {
                    var target = WriteTarget(increment.Operand, scope);
                    var current = Expression(increment.Operand, scope);
                    if (target is not null && current is not null)
                        Writer.Line($"{target} := {Parenthesize(current, Precedence.Sum)} {increment.Operator[0]} 1", position);
                    return;
                }
                case TsCall { Callee: TsIdentifier { Name: "fire" } } fire:
                {
                    if (fire.Arguments.Count is < 1 or > 2 || fire.Arguments[0] is not TsIdentifier fired
                        || fire.Arguments.Count == 2 && fire.Arguments[1] is not TsString)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, fire.Position, "fire takes a named node and an optional operation: fire(wait), fire(wait, \"Run\")");
                        return;
                    }
                    var via = fire.Arguments.Count == 2 ? " via " + Operation(((TsString)fire.Arguments[1]).Value) : "";
                    Writer.Line("fire " + fired.Name + via, position);
                    return;
                }
                case TsCall { Callee: TsIdentifier { Name: "emit" } } emit:
                    if (emit.Arguments.Count != 1 || emit.Arguments[0] is not TsString output)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, emit.Position, "emit takes the name of a module's impulse output: emit(\"Done\")");
                        return;
                    }
                    if (CheckName(output.Value, emit.Position) && RcodeLexical.IsIdentifier(output.Value))
                        Writer.Line("emit " + output.Value, position);
                    else if (RcodeLexical.IsIdentifier(output.Value))
                        return;
                    else
                        Refuse(RefusalCodes.UnsupportedSyntax, emit.Position, $"\"{output.Value}\" cannot name an output");
                    return;
                case TsCall:
                    WriteNodeStep(expression, null, scope, position);
                    return;
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, position, "a step of an impulse chain is a node call, a write, if, fire or emit");
                    return;
            }
        }

        private static string Operation(string operation) => operation == "*" ? "*" : operation;

        /// <summary>A node fired by the chain: T({ inputs }, { Output: () => { ... } }), via(T(...), "Operation", { ... }), a module use.</summary>
        private void WriteNodeStep(TsExpression expression, string? name, Scope scope, TsPosition position)
        {
            string? via = null;
            if (expression is TsCall { Callee: TsIdentifier { Name: "via" } } viaCall)
            {
                if (viaCall.Arguments.Count is < 2 or > 3 || viaCall.Arguments[0] is not TsCall inner || viaCall.Arguments[1] is not TsString operation)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, viaCall.Position, "via takes a node call, the operation's name and optional output blocks: via(If({ Condition: c }), \"Run\")");
                    return;
                }
                via = Operation(operation.Value);
                if (viaCall.Arguments.Count == 3)
                    inner = inner with { Arguments = [.. inner.Arguments.Count == 0 ? [new TsObject([], inner.Position)] : inner.Arguments.Take(1), viaCall.Arguments[2]] };
                expression = inner;
            }
            if (expression is not TsCall { Callee: TsIdentifier callee } call || GraphStatements.Contains(callee.Name))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, "a named step is a node call: const wait = StartAsyncTask()");
                return;
            }

            TsObject? outputs = null;
            var inputs = call;
            if (call.Arguments.Count == 2)
            {
                outputs = call.Arguments[1] as TsObject;
                if (outputs is null)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, call.Arguments[1].Position, "a node's output blocks are an object: { Next: () => { ... } }");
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
                if (block is not TsFunctionExpression function || !IsBodyFunction(function, $"the output block {property.Key}"))
                {
                    if (block is not TsFunctionExpression)
                        Refuse(RefusalCodes.UnsupportedSyntax, block.Position, $"the output block {property.Key} is () => {{ ... }}");
                    continue;
                }
                Writer.Open(property.Key!, property.Position);
                WriteSteps(function.Body!.Statements, scope);
                Writer.Close(property.Position);
            }
            Writer.Close(position);
        }

        private void WriteIf(TsIf branch, Scope scope)
        {
            var condition = Expression(branch.Condition, scope);
            if (condition is null)
                return;
            Writer.Open("if " + condition.Text, branch.Position);
            WriteSteps(StatementsOf(branch.Then), scope);
            var current = branch;
            while (current.Else is TsIf elseIf)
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

        private static IReadOnlyList<TsStatement> StatementsOf(TsStatement statement) => statement is TsBlock block ? block.Statements : [statement];

        /// <summary>for (let i = 0; i &lt; n; i++) { ... }: a For node whose Iteration is i. Any other for has no count
        /// ProtoFlux could give it.</summary>
        private void WriteFor(TsFor loop, Scope scope)
        {
            var index = CountedLoopIndex(loop);
            if (index is null)
            {
                Refuse(RefusalCodes.UnboundedLoop, loop.Position,
                    "for: only the counted form for (let i = 0; i < count; i++) has a For node; ProtoFlux has no loop without a count");
                return;
            }
            var count = Expression(((TsBinary)loop.Condition!).Right, scope);
            if (count is null)
                return;
            if (!CheckName(index, loop.Position))
                return;
            var nodeName = index;
            for (int suffix = 2; scope.Names.ContainsKey(nodeName) && scope.Names[nodeName].Kind != NameKind.LoopIndex || _loopNames.Contains(nodeName); suffix++)
                nodeName = $"{index}_{suffix}";
            _loopNames.Add(nodeName);
            var previous = scope.Names.TryGetValue(index, out var shadowed) ? shadowed : ((NameKind, string)?)null;
            scope.Names[index] = (NameKind.LoopIndex, nodeName + ".Iteration");
            Writer.Open($"For(Count = {count.Text}) as {nodeName}", loop.Position);
            Writer.Open("LoopIteration", loop.Body.Position);
            WriteSteps(StatementsOf(loop.Body), scope);
            Writer.Close(loop.Body.Position);
            Writer.Close(loop.Position);
            if (previous is { } restore)
                scope.Names[index] = restore;
            else
                scope.Names.Remove(index);
        }

        private readonly HashSet<string> _loopNames = new(StringComparer.Ordinal);

        private static string? CountedLoopIndex(TsFor loop)
        {
            if (loop.Initializer is not TsVariableStatement { Kind: "let", Declarators: [{ Name: { } index, Value: TsNumber { Text: "0" } }] })
                return null;
            if (loop.Condition is not TsBinary { Operator: "<", Left: TsIdentifier conditionIndex } || conditionIndex.Name != index)
                return null;
            bool counts = loop.Update switch
            {
                TsUnary { Operator: "++", Operand: TsIdentifier incremented } => incremented.Name == index,
                TsAssignment { Operator: "+=", Target: TsIdentifier incremented, Value: TsNumber { Text: "1" } } => incremented.Name == index,
                _ => false,
            };
            if (!counts || WritesName(loop.Body, index))
                return null;
            return index;
        }

        private static bool WritesName(TsStatement statement, string name) => statement switch
        {
            TsBlock block => block.Statements.Any(inner => WritesName(inner, name)),
            TsIf branch => WritesName(branch.Then, name) || branch.Else is not null && WritesName(branch.Else, name),
            TsExpressionStatement { Expression: TsAssignment { Target: TsIdentifier target } } => target.Name == name,
            TsExpressionStatement { Expression: TsUnary { Operator: "++" or "--", Operand: TsIdentifier target } } => target.Name == name,
            _ => false,
        };

        private void WriteAssignment(TsAssignment assignment, Scope scope)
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
            Writer.Line($"{target} := {Parenthesize(current, level.Precedence)} {level.Text} {Parenthesize(value, level.Precedence + 1)}", assignment.Position);
        }

        /// <summary>What a write goes into: a dynamic variable, a store named with let, or a field of the object.</summary>
        private string? WriteTarget(TsExpression target, Scope scope)
        {
            switch (target)
            {
                case TsIdentifier identifier when scope.Names.TryGetValue(identifier.Name, out var bound):
                    if (bound.Kind is NameKind.Store)
                        return identifier.Name;
                    Refuse(RefusalCodes.UnsupportedSyntax, identifier.Position,
                        bound.Kind == NameKind.LoopIndex ? $"the loop index {identifier.Name} is the For node's count, which a step cannot write"
                            : $"{identifier.Name} is a const: a store that steps write is declared with let");
                    return null;
                case TsIndex or TsAs or TsMember or TsIdentifier or TsParenthesized:
                {
                    var rendered = Expression(target is TsParenthesized parenthesized ? parenthesized.Inner : target, scope);
                    return rendered?.Text;
                }
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, target.Position, "a write goes into $[\"Path\"], a let store or a field of the object");
                    return null;
            }
        }
    }
}
