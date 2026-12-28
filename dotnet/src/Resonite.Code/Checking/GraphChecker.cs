using System.Text.RegularExpressions;
using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;

namespace Resonite.Code.Checking;

internal sealed partial class GraphChecker(Catalog catalog, FindingList findings, IReadOnlyDictionary<string, ModuleDeclaration> modules, ObjectChecker? owner)
{
    private enum NameKind
    {
        Let,
        Step,
        ModuleInput,
    }

    private sealed record NameEntry(NameKind Kind, SourcePosition Position, Expression? Value, NodeStep? Step);

    // Node and Module are both null for a value constructor such as `float3(...)`.
    private sealed record Callable(CatalogNode? Node, ModuleDeclaration? Module);

    private readonly Dictionary<string, NameEntry> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InputItem> _graphInputs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedGraphInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InputItem> _moduleImpulseInputs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedImpulseInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OutputItem> _moduleOutputs = new(StringComparer.Ordinal);
    private readonly Dictionary<CallExpression, Callable?> _callables = new(ReferenceEqualityComparer.Instance);
    private readonly List<(CallExpression Call, CatalogNode Node)> _unboundRunners = [];
    private bool _isModule;
    private bool _hasRunner;

    [GeneratedRegex("^(bool|byte|sbyte|short|ushort|int|uint|long|ulong|float|double)[234]$|^(floatQ|doubleQ|euler|colorX|color)$")]
    private static partial Regex ConstructorName();

    public void CheckGraph(GraphDeclaration graph) => CheckBody(graph.Items, isModule: false, graph.Name);

    public void CheckModule(ModuleDeclaration module) => CheckBody(module.Items, isModule: true, module.Name);

    private void CheckBody(IReadOnlyList<GraphItem> items, bool isModule, string name)
    {
        _isModule = isModule;
        foreach (var item in items)
            Collect(item);

        // Lets first, so an expression that reads a let finds its type whatever the order of the text.
        foreach (var let in items.OfType<LetItem>())
            CheckExpression(let.Value);

        foreach (var item in items)
        {
            switch (item)
            {
                case RunsItem runs:
                    _hasRunner = true;
                    CheckExpression(runs.User);
                    break;
                case InputItem { Default: { } value }:
                    CheckExpression(value);
                    break;
                case OutputItem { Value: { } value }:
                    CheckExpression(value);
                    break;
                case WhenItem whenItem:
                    CheckEntry(whenItem.Entry);
                    CheckSteps(whenItem.Steps);
                    break;
                case DriveItem drive:
                    CheckDrive(drive);
                    break;
            }
        }

        if (!isModule && !_hasRunner)
        {
            foreach (var (call, node) in _unboundRunners)
                findings.Error(FindingCodes.MissingRunner, call.Position,
                    $"{TypeText.Format(call.Type)} fires by itself and graph {name} names no runner: write 'runs <user>' or give it {node.Fires!.Port}");
        }

        foreach (var input in _graphInputs.Values.Where(input => !_usedGraphInputs.Contains(input.Name)))
            findings.Warning(FindingCodes.UnusedInput, input.Position, $"input {input.Name} of {name} is never read");
        foreach (var (inputName, entry) in _names.Where(pair => pair.Value.Kind == NameKind.ModuleInput && !_usedNames.Contains(pair.Key)))
            findings.Warning(FindingCodes.UnusedInput, entry.Position, $"input {inputName} of module {name} is never read");
        foreach (var input in _moduleImpulseInputs.Values.Where(input => !_usedImpulseInputs.Contains(input.Name)))
            findings.Warning(FindingCodes.UnusedInput, input.Position, $"impulse input {input.Name} of module {name} fires nothing");
    }

    private void Collect(GraphItem item)
    {
        switch (item)
        {
            case LetItem let:
                Define(let.Name, new NameEntry(NameKind.Let, let.Position, let.Value, null));
                break;
            case InputItem input when !_isModule:
                RecordInputType(input);
                if (input.IsImpulse)
                    findings.Error(FindingCodes.UnknownPort, input.Position, "an impulse input belongs to a module; a graph is fired by its entry nodes");
                else if (!_graphInputs.TryAdd(input.Name, input))
                    findings.Error(FindingCodes.NameTwice, input.Position, $"the input {input.Name} is declared twice");
                break;
            case InputItem input when input.IsImpulse:
                if (!_moduleImpulseInputs.TryAdd(input.Name, input) || _names.ContainsKey(input.Name))
                    findings.Error(FindingCodes.NameTwice, input.Position, $"the name {input.Name} is defined twice");
                break;
            case InputItem input:
                RecordInputType(input);
                Define(input.Name, new NameEntry(NameKind.ModuleInput, input.Position, null, null));
                break;
            case OutputItem output:
                if (!_moduleOutputs.TryAdd(output.Name, output))
                    findings.Error(FindingCodes.NameTwice, output.Position, $"the output {output.Name} is declared twice");
                break;
            case WhenItem whenItem:
                CollectSteps(whenItem.Steps);
                break;
        }
    }

    private void CollectSteps(IReadOnlyList<Step> steps)
    {
        foreach (var step in steps)
        {
            switch (step)
            {
                case NodeStep node:
                    if (node.Name is not null)
                        Define(node.Name, new NameEntry(NameKind.Step, node.Position, null, node));
                    foreach (var block in node.Outputs)
                        CollectSteps(block.Steps);
                    break;
                case IfStep branch:
                    CollectSteps(branch.Then);
                    if (branch.Else is not null)
                        CollectSteps(branch.Else);
                    break;
            }
        }
    }

    private void Define(string name, NameEntry entry)
    {
        if (_names.ContainsKey(name) || _moduleImpulseInputs.ContainsKey(name))
            findings.Error(FindingCodes.NameTwice, entry.Position, $"the name {name} is defined twice");
        else
            _names[name] = entry;
    }

    private void CheckEntry(Expression entry)
    {
        if (_isModule && entry is NameExpression trigger && _moduleImpulseInputs.ContainsKey(trigger.Name))
        {
            _usedImpulseInputs.Add(trigger.Name);
            return;
        }

        if (entry is not MemberExpression { } member)
        {
            findings.Error(FindingCodes.UnknownOutput, entry.Position, "'when' takes an impulse output of an entry node: when Node(...).Output");
            return;
        }

        var callable = ResolveCallable(member.Target);
        if (callable is null)
            return;
        var outputs = ImpulseOutputs(callable);
        if (!outputs.Contains(member.Member))
            findings.Error(FindingCodes.UnknownOutput, member.Position, $"{CallableName(callable)} has no impulse output '{member.Member}'; it has {List(outputs)}");
    }

    private void CheckSteps(IReadOnlyList<Step> steps)
    {
        foreach (var step in steps)
        {
            switch (step)
            {
                case NodeStep node:
                    CheckNodeStep(node);
                    break;
                case WriteStep write:
                    CheckWrite(write);
                    break;
                case IfStep branch:
                    CheckExpression(branch.Condition);
                    CheckSteps(branch.Then);
                    if (branch.Else is not null)
                        CheckSteps(branch.Else);
                    break;
                case FireStep fire:
                    CheckFire(fire);
                    break;
                case EmitStep emit:
                    if (!_isModule)
                        findings.Error(FindingCodes.EmitOutsideModule, emit.Position, "'emit' fires a module's impulse output, and this is a graph");
                    else if (!_moduleOutputs.TryGetValue(emit.Output, out var output) || !output.IsImpulse)
                        findings.Error(FindingCodes.EmitOutsideModule, emit.Position, $"the module declares no impulse output {emit.Output}");
                    break;
            }
        }
    }

    private void CheckNodeStep(NodeStep step)
    {
        var callable = CheckCall(step.Call);
        if (callable is null)
        {
            if (ConstructorName().IsMatch(step.Call.Type.Name))
                findings.Error(FindingCodes.UnknownOperation, step.Position, $"{TypeText.Format(step.Call.Type)}(...) is a value, not a step");
            return;
        }

        var operations = Operations(callable);
        if (operations.Count == 0)
        {
            findings.Error(FindingCodes.UnknownOperation, step.Position, $"{CallableName(callable)} has no impulse input, so nothing can fire it");
            return;
        }

        if (step.Via is not null && !operations.Contains(step.Via))
            findings.Error(FindingCodes.UnknownOperation, step.Position, $"{CallableName(callable)} has no impulse input '{step.Via}'; it has {List(operations)}");
        var outputs = ImpulseOutputs(callable);
        foreach (var block in step.Outputs)
        {
            if (!outputs.Contains(block.Output))
                findings.Error(FindingCodes.UnknownOutput, block.Position, $"{CallableName(callable)} has no impulse output '{block.Output}'; it has {List(outputs)}");
            CheckSteps(block.Steps);
        }
    }

    private void CheckWrite(WriteStep write)
    {
        string? targetType = null;
        switch (write.Target)
        {
            case VariableExpression variable:
                CheckExpression(variable);
                targetType = TypeOf(variable);
                break;
            case ReferenceExpression { Members.Count: > 0 } field:
                if (ResolveReference(field) is { IsMember: false })
                    findings.Error(FindingCodes.WriteTarget, write.Position, $"{field} is not a field");
                else
                    targetType = TypeOf(field);
                break;
            case NameExpression name when _names.TryGetValue(name.Name, out var entry):
                _usedNames.Add(name.Name);
                var callable = entry.Value is not null ? ResolveCallable(entry.Value) : null;
                if (callable?.Node is not { IsVariable: true })
                    findings.Error(FindingCodes.WriteTarget, write.Position, $"{name.Name} is not a store: a write takes a variable ($Path), a field (@id.Member) or a named StoredValue, LocalValue or other variable node");
                else
                    targetType = TypeOf(name);
                break;
            case NameExpression name:
                findings.Error(FindingCodes.UndefinedName, name.Position, $"{name.Name} is not defined in this graph");
                break;
            default:
                findings.Error(FindingCodes.WriteTarget, write.Position, "a write takes a variable ($Path), a field (@id.Member) or a named store");
                break;
        }

        CheckExpression(write.Value);
        CheckAssignable(write.Value, targetType, write.Value.Position, $"the write to {Describe(write.Target)}");
    }

    private static string Describe(Expression target) => target switch
    {
        VariableExpression variable => "$" + variable.Path,
        ReferenceExpression reference => reference.ToString(),
        NameExpression name => name.Name,
        _ => "the target",
    };

    private void CheckFire(FireStep fire)
    {
        if (!_names.TryGetValue(fire.Name, out var entry) || entry.Step is null)
        {
            findings.Error(FindingCodes.UndefinedName, fire.Position, $"'fire {fire.Name}' names no node step of this graph; name one with 'as {fire.Name}'");
            return;
        }

        _usedNames.Add(fire.Name);
        var callable = CheckCall(entry.Step.Call);
        if (callable is null)
            return;
        var operations = Operations(callable);
        var via = fire.Via ?? operations.FirstOrDefault();
        if (via is null || !operations.Contains(via))
            findings.Error(FindingCodes.UnknownOperation, fire.Position, $"{CallableName(callable)} has no impulse input '{via}'; it has {List(operations)}");
    }

    private void CheckDrive(DriveItem drive)
    {
        if (drive.Target.Members.Count == 0)
            findings.Error(FindingCodes.WriteTarget, drive.Position, $"a drive targets a field: drive {drive.Target}.Member = ...");
        else if (ResolveReference(drive.Target) is not null)
            owner?.RecordDrive(drive.Target, drive.Position);
        CheckExpression(drive.Value);
        if (drive.Target.Members.Count > 0)
            CheckAssignable(drive.Value, TypeOf(drive.Target), drive.Value.Position, $"the drive of {drive.Target}");
    }

    private void CheckExpression(Expression expression)
    {
        switch (expression)
        {
            case LiteralExpression:
                return;
            case NameExpression name:
                if (_names.ContainsKey(name.Name))
                    _usedNames.Add(name.Name);
                else
                    findings.Error(FindingCodes.UndefinedName, name.Position, $"{name.Name} is not defined in this graph{Checker.Suggest(name.Name, _names.Keys)}");
                return;
            case ReferenceExpression reference:
                ResolveReference(reference);
                return;
            case VariableExpression variable:
                if (Checker.VariablePathProblem(variable.Path) is { } problem)
                    findings.Error(FindingCodes.VariablePath, variable.Position, problem);
                if (variable.Type is null && owner?.Model.Variables.ContainsKey(variable.Path) != true)
                    findings.Error(FindingCodes.UndefinedName, variable.Position, $"the object declares no variable {variable.Path}; declare it with var, or write its type: $({variable.Path}: Type)");
                return;
            case CallExpression call:
                CheckCall(call);
                return;
            case MemberExpression member:
                CheckOutput(member);
                return;
            case UnaryExpression unary:
                CheckExpression(unary.Operand);
                ResolveOperator(unary);
                return;
            case BinaryExpression binary:
                CheckExpression(binary.Left);
                CheckExpression(binary.Right);
                ResolveOperator(binary);
                return;
            case ConditionalExpression conditional:
                CheckExpression(conditional.Condition);
                CheckExpression(conditional.WhenTrue);
                CheckExpression(conditional.WhenFalse);
                ResolveOperator(conditional);
                return;
            case ListExpression list:
                foreach (var item in list.Items)
                    CheckExpression(item);
                return;
        }
    }

    private void CheckOutput(MemberExpression member)
    {
        var callable = ResolveCallable(member.Target);
        if (callable is null)
            return;
        var outputs = DataOutputs(callable);
        if (!outputs.Contains(member.Member))
            findings.Error(FindingCodes.UnknownOutput, member.Position, $"{CallableName(callable)} has no output '{member.Member}'; it has {List(outputs)}");
    }

    private Callable? ResolveCallable(Expression target)
    {
        switch (target)
        {
            case CallExpression call:
                return CheckCall(call);
            case NameExpression name when _names.TryGetValue(name.Name, out var entry):
                _usedNames.Add(name.Name);
                if (entry.Step is not null)
                    return CheckCall(entry.Step.Call);
                if (entry.Value is CallExpression letCall)
                    return CheckCall(letCall);
                findings.Error(FindingCodes.UnknownOutput, name.Position, $"{name.Name} is a value, not a node with outputs");
                return null;
            default:
                CheckExpression(target);
                if (target is not NameExpression)
                    findings.Error(FindingCodes.UnknownOutput, target.Position, "only a node or a module use has outputs to read");
                return null;
        }
    }

    private Callable? CheckCall(CallExpression call)
    {
        if (_callables.TryGetValue(call, out var known))
            return known;
        _callables[call] = null;
        var callable = ResolveCall(call);
        _callables[call] = callable;
        return callable;
    }

    private Callable? ResolveCall(CallExpression call)
    {
        var typeName = call.Type;
        if (typeName.Arguments.Count == 0 && ConstructorName().IsMatch(typeName.Name))
        {
            foreach (var argument in call.Arguments)
                if (argument.Value is not NameExpression)
                    CheckExpression(argument.Value);
            return null;
        }

        if (typeName.Arguments.Count == 0 && modules.TryGetValue(typeName.Name, out var module))
        {
            CheckModuleUse(call, module);
            return new Callable(null, module);
        }

        var node = catalog.FindNode(typeName.Name, typeName.Arguments.Count);
        if (node is null)
        {
            var names = catalog.Nodes.Keys.Select(Catalog.KeyBaseName).Concat(modules.Keys);
            findings.Error(FindingCodes.UnknownNode, call.Position, $"the catalog has no node {TypeText.Format(typeName)}{Checker.Suggest(typeName.Name, names)}");
            foreach (var argument in call.Arguments)
                CheckExpression(argument.Value);
            return null;
        }

        var argumentTexts = typeName.Arguments.Select(TypeText.Format).ToList();
        var argumentsKnown = true;
        foreach (var argument in typeName.Arguments)
            if (!ValueShapes.IsKnownType(TypeText.Format(argument), catalog))
            {
                findings.Error(FindingCodes.UnknownType, argument.Position, $"{TypeText.Format(argument)} is not a type the catalog knows");
                argumentsKnown = false;
            }

        if (argumentsKnown && argumentTexts.Count > 0)
            TypeArguments.Check(typeName.Name, argumentTexts, TypeArguments.Of(node),
                (name, count) => catalog.FindNode(name, count) is { } twin ? TypeArguments.Of(twin) : null, catalog, typeName.Position, findings);
        var members = node.Members.Where(member => !member.Key.StartsWith('_'))
            .Select(member => KeyValuePair.Create(member.Key, member.Value.Type ?? member.Value.Target ?? ""));
        var ports = node.Inputs.Concat(node.References).Concat(members)
            .ToDictionary(pair => pair.Key, pair => TypeText.Substitute(pair.Value, node.TypeParameters, argumentTexts));
        foreach (var argument in call.Arguments)
        {
            if (argument.Name is null)
            {
                findings.Error(FindingCodes.UnknownPort, argument.Position, $"the inputs of {node.Name} are named: Port = value");
                CheckExpression(argument.Value);
                continue;
            }

            if (!ports.TryGetValue(argument.Name, out var portType))
            {
                findings.Error(FindingCodes.UnknownPort, argument.Position, $"{TypeText.Format(typeName)} has no input '{argument.Name}'; it has {List(ports.Keys)}");
                CheckExpression(argument.Value);
                continue;
            }

            if (argument.Value is NameExpression enumValue && catalog.FindType(portType) is { Kind: TypeKind.Enum } enumType && !_names.ContainsKey(enumValue.Name))
            {
                if (!enumType.Values.Contains(enumValue.Name))
                    findings.Error(FindingCodes.ValueShape, argument.Position, $"{enumType.Name} has no value {enumValue.Name}; it has {List(enumType.Values)}");
                continue;
            }

            CheckExpression(argument.Value);
            var owner = $"{TypeText.Format(typeName)}.{argument.Name}";
            if (node.Inputs.ContainsKey(argument.Name))
            {
                CheckAssignable(argument.Value, portType, argument.Position, owner);
                if (node.Outputs.Values.FirstOrDefault() == "decimal")
                    WarnOfDecimalCast(argument.Value);
            }
            else if (node.Members.ContainsKey(argument.Name))
            {
                CheckMemberValue(argument.Value, portType, argument.Position, owner);
            }
        }

        if (node.Fires is { } fires && call.Arguments.All(argument => argument.Name != fires.Port))
            _unboundRunners.Add((call, node));
        return new Callable(node, null);
    }

    // A node's own member is saved with the node, so nothing can be wired into it.
    private void CheckMemberValue(Expression value, string type, SourcePosition position, string owner)
    {
        switch (value)
        {
            case LiteralExpression { Kind: LiteralKind.Null }:
                return;
            case LiteralExpression or ReferenceExpression or UnaryExpression { Operator: "-", Operand: LiteralExpression }:
            case CallExpression call when catalog.FindNode(call.Type.Name, call.Type.Arguments.Count) is null:
                CheckAssignable(value, type, position, owner);
                return;
            default:
                findings.Error(FindingCodes.ValueShape, position, $"{owner} is a member of the node: it takes a constant or @id");
                return;
        }
    }

    private void CheckModuleUse(CallExpression call, ModuleDeclaration module)
    {
        var inputs = module.Items.OfType<InputItem>().Where(input => !input.IsImpulse).DistinctBy(input => input.Name).ToDictionary(input => input.Name);
        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in call.Arguments)
        {
            if (argument.Name is null || !inputs.ContainsKey(argument.Name))
            {
                var problem = argument.Name is null ? $"the inputs of module {module.Name} are named" : $"module {module.Name} has no input '{argument.Name}'";
                findings.Error(FindingCodes.UnknownPort, argument.Position, $"{problem}; it has {List(inputs.Keys)}");
            }
            else
            {
                given.Add(argument.Name);
            }

            CheckExpression(argument.Value);
        }

        foreach (var input in inputs.Values)
            if (input.Default is null && !input.DefaultUnwired && !given.Contains(input.Name))
                findings.Error(FindingCodes.MissingInput, call.Position, $"module {module.Name} needs its input {input.Name}");
    }

    private ResolvedReference? ResolveReference(ReferenceExpression reference)
    {
        if (_references.TryGetValue(reference, out var known))
            return known;
        return _references[reference] = ResolveReferenceOnce(reference);
    }

    private ResolvedReference? ResolveReferenceOnce(ReferenceExpression reference)
    {
        if (_graphInputs.ContainsKey(reference.Id))
        {
            _usedGraphInputs.Add(reference.Id);
            return null;
        }

        if (owner is null)
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference} names nothing: a graph outside an object reaches elements through its 'in' inputs");
            return null;
        }

        return owner.Resolve(reference);
    }

    private static IReadOnlyList<string> Operations(Callable callable) => callable.Node is { } node
        ? node.Operations
        : callable.Module!.Items.OfType<InputItem>().Where(input => input.IsImpulse).Select(input => input.Name).ToList();

    private static IReadOnlyList<string> ImpulseOutputs(Callable callable) => callable.Node is { } node
        ? node.ImpulseOutputs
        : callable.Module!.Items.OfType<OutputItem>().Where(output => output.IsImpulse).Select(output => output.Name).ToList();

    private static IReadOnlyList<string> DataOutputs(Callable callable) => callable.Node is { } node
        ? node.Outputs.Keys.Where(output => output != "*").ToList()
        : callable.Module!.Items.OfType<OutputItem>().Where(output => !output.IsImpulse).Select(output => output.Name).ToList();

    private static string CallableName(Callable callable) => callable.Node?.Name ?? $"module {callable.Module!.Name}";

    private static string List(IEnumerable<string> names)
    {
        var listed = names.ToList();
        return listed.Count == 0 ? "none" : string.Join(", ", listed);
    }
}
