using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Syntax;

namespace Resonite.Code.Lowering;

public sealed class LoweringException(SourcePosition position, string message) : Exception($"{position}: {message}")
{
    public SourcePosition Position { get; } = position;
}

// A checked graph as the ProtoFlux nodes and wires the engine builds for it. Which node a construct becomes is
// read from the engine's own node set (the generated catalog) and was settled against the decompile:
// a constant is ValueInput<T> (ValueObjectInput<T> for an object type); $Path reads through
// DynamicVariableValueInput<T> (Object for an object type) and writes through WriteDynamicValueVariable<T>;
// @id is ElementSource<T> (SlotSource for a slot) and @id.Member is ValueSource<T>, ObjectValueSource<T> or
// ReferenceSource<T>, whose Source is a global port; a field or store is written by ValueWrite<T> or ObjectWrite<T>
// through its Variable; a drive is ValueFieldDrive<T>, ObjectFieldDrive<T> or ReferenceDrive<T>. A global port is
// filled by a companion component (GlobalReference<T>, GlobalValue<T>); when the text gives it a computed value
// (a runner from GetActiveUserSelf()), a drive node writes that value into the companion.
public static class GraphLowering
{
    public static FluxGraph Lower(GraphDeclaration graph, CheckResult checkResult, Catalog catalog, ObjectModel? owner)
    {
        if (checkResult.HasErrors)
            throw new LoweringException(graph.Position, "the file has errors; check it before lowering its graphs");
        return new Lowerer(catalog, checkResult, owner).Lower(graph.Items);
    }
}

internal sealed class Lowerer(Catalog catalog, CheckResult checkResult, ObjectModel? owner)
{
    private sealed record Source(string NodeId, string? Output, string Type);

    private sealed record PendingNode(string Id, CatalogNode Node, IReadOnlyList<string> Arguments, string? Name)
    {
        public Dictionary<string, NodeValue> Members { get; } = new(StringComparer.Ordinal);
        public ReferenceExpression? DriveTarget { get; set; }
        public CompanionTarget? DrivesCompanion { get; set; }
    }

    private const string NextOutput = "Next";
    private const string OwnOperation = "*";
    private const string SlotType = "Slot";
    // UserUpdateBase: a null UpdatingUser falls back to the host unless SkipIfNull holds true.
    private const string SkipIfNullPort = "SkipIfNull";
    private static readonly string[] SuccessOutputs = ["OnSuccess", "OnWritten"];
    private static readonly HashSet<string> ObjectValueTypes = new(StringComparer.Ordinal) { "string", "Uri" };

    private readonly FluxGraph _graph = new();
    private readonly List<PendingNode> _pending = [];
    private readonly Dictionary<string, LetItem> _lets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Source> _letSources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingNode> _namedSteps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InputItem> _inputs = new(StringComparer.Ordinal);
    private Expression? _runner;
    private int _counter;

    public FluxGraph Lower(IReadOnlyList<GraphItem> items)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case LetItem let:
                    _lets[let.Name] = let;
                    break;
                case InputItem input when !input.IsImpulse:
                    _inputs[input.Name] = input;
                    break;
                case RunsItem runs:
                    _runner = runs.User;
                    break;
                case InputItem or OutputItem:
                    throw new LoweringException(item.Position, "a module's impulse inputs and outputs are not lowered yet");
            }
        }

        foreach (var item in items)
            CollectNamedSteps(item);

        foreach (var item in items)
        {
            switch (item)
            {
                case LetItem let:
                    LetSource(let.Name);
                    break;
                case WhenItem whenItem:
                    var (entryNode, entryOutput) = Entry(whenItem.Entry);
                    Steps(whenItem.Steps, entryNode.Id, entryOutput);
                    break;
                case DriveItem drive:
                    Drive(drive);
                    break;
            }
        }

        foreach (var pending in _pending)
        {
            var type = DisplayType(pending.Node, pending.Arguments);
            _graph.Nodes.Add(new FluxNode(pending.Id, type, Panel(pending), pending.Name,
                new NodeContent(pending.Members, pending.DriveTarget, pending.DrivesCompanion)));
        }

        return _graph;
    }

    private void CollectNamedSteps(GraphItem item)
    {
        if (item is not WhenItem whenItem)
            return;
        CollectNamedSteps(whenItem.Steps);
    }

    private void CollectNamedSteps(IReadOnlyList<Step> steps)
    {
        foreach (var step in steps)
        {
            switch (step)
            {
                case NodeStep { Name: { } name } node:
                    _namedSteps[name] = NewNode(node.Call, name);
                    foreach (var block in node.Outputs)
                        CollectNamedSteps(block.Steps);
                    break;
                case NodeStep node:
                    foreach (var block in node.Outputs)
                        CollectNamedSteps(block.Steps);
                    break;
                case IfStep branch:
                    CollectNamedSteps(branch.Then);
                    if (branch.Else is not null)
                        CollectNamedSteps(branch.Else);
                    break;
            }
        }
    }

    // A node created for a call, its inputs wired. A named step is created once, before the chains that fire it.
    private PendingNode NewNode(CallExpression call, string? name)
    {
        var node = catalog.FindNode(call.Type.Name, call.Type.Arguments.Count)
            ?? throw new LoweringException(call.Position, $"{TypeText.Format(call.Type)} is a module use; module uses are not lowered yet");
        var arguments = call.Type.Arguments.Select(TypeText.Format).ToList();
        var pending = Add(node, arguments, name);
        foreach (var argument in call.Arguments)
            Argument(pending, argument.Name!, argument.Value);
        if (node.Fires is { } fires && call.Arguments.All(argument => argument.Name != fires.Port) && _runner is not null)
            Argument(pending, fires.Port, _runner);
        return pending;
    }

    private PendingNode Add(CatalogNode node, IReadOnlyList<string> arguments, string? name = null)
    {
        var pending = new PendingNode(name ?? $"n{++_counter}", node, arguments, name);
        _pending.Add(pending);
        return pending;
    }

    private string Bind(PendingNode pending, string type) => TypeText.Substitute(type, pending.Node.TypeParameters, pending.Arguments);

    private void Argument(PendingNode pending, string port, Expression value)
    {
        var node = pending.Node;
        if (node.Inputs.TryGetValue(port, out var inputType))
        {
            if (IsNull(value))
                return;
            var bound = Bind(pending, inputType);
            Wire(Value(value, bound), pending.Id, port, bound);
            return;
        }

        if (node.References.TryGetValue(port, out var referenceType))
        {
            var bound = Bind(pending, referenceType);
            if (IsNodeReference(bound))
            {
                var source = Value(value, bound);
                _graph.Reads.Add(new DataWire(source.NodeId, source.Output, pending.Id, port, InputKind.Other, bound, InputShape.Reference));
                return;
            }

            Global(pending, port, bound, value);
            return;
        }

        if (node.Members.TryGetValue(port, out var member))
        {
            pending.Members[port] = value is ReferenceExpression reference
                ? new ElementNodeValue(reference)
                : new LiteralNodeValue(value, Bind(pending, member.Type ?? member.Target ?? ""));
            return;
        }

        throw new LoweringException(value.Position, $"{pending.Node.Name} has no port or member {port}");
    }

    // A global port: the companion holds an element of the object, a constant, or nothing for whoever places the graph;
    // a computed value is driven into the companion every update.
    private void Global(PendingNode pending, string port, string type, Expression value)
    {
        switch (value)
        {
            case LiteralExpression { Kind: LiteralKind.Null }:
                pending.Members[port] = new GlobalNodeValue(null, type);
                return;
            case LiteralExpression literal:
                pending.Members[port] = new GlobalNodeValue(null, type, literal);
                return;
            case ReferenceExpression reference when _inputs.ContainsKey(reference.Id):
                pending.Members[port] = new GlobalNodeValue(null, type);
                return;
            case ReferenceExpression reference:
                pending.Members[port] = new GlobalNodeValue(reference, type);
                return;
        }

        pending.Members[port] = new GlobalNodeValue(null, type);
        // a runner filled by a drive is empty until the drive first runs, and must not fall back to the host meanwhile
        if (pending.Node.Fires?.Port == port && pending.Node.References.ContainsKey(SkipIfNullPort) && !pending.Members.ContainsKey(SkipIfNullPort))
            pending.Members[SkipIfNullPort] = new GlobalNodeValue(null, "bool", new LiteralExpression(LiteralKind.Boolean, true, value.Position));
        var source = Value(value, type);
        var (driveFamily, drivePort) = IsUnmanaged(type) ? ("ValueFieldDrive", "Value") : IsReferenceType(type) ? ("ReferenceDrive", "Target") : ("ObjectFieldDrive", "Value");
        var drive = Add(Node(driveFamily, 1, value.Position), [type]);
        drive.DrivesCompanion = new CompanionTarget(pending.Id, port);
        Wire(source, drive.Id, drivePort, type);
    }

    private void Wire(Source source, string target, string port, string portType) =>
        _graph.Reads.Add(new DataWire(source.NodeId, source.Output, target, port, IsUnmanaged(portType) ? InputKind.Value : InputKind.Object, portType));

    private Source Value(Expression value, string? expected)
    {
        switch (value)
        {
            case LiteralExpression literal:
                return Constant(literal, expected ?? LiteralType(literal));
            case CallExpression call when catalog.FindNode(call.Type.Name, call.Type.Arguments.Count) is null && IsConstructor(call):
                if (call.Arguments.Any(argument => !IsConstant(argument.Value)))
                    throw new LoweringException(call.Position, $"{TypeText.Format(call.Type)}(...) built from values that are not constants is not lowered yet: use the Pack node");
                return Constant(call, call.Type.Name == "euler" ? "floatQ" : call.Type.Name);
            case CallExpression call:
                return Whole(NewNode(call, null), call.Position);
            case NameExpression name:
                return Named(name);
            case MemberExpression member:
                var target = member.Target switch
                {
                    CallExpression call => NewNode(call, null),
                    NameExpression stepName when _namedSteps.TryGetValue(stepName.Name, out var step) => step,
                    NameExpression letName when _lets.ContainsKey(letName.Name) => Pending(LetSource(letName.Name).NodeId),
                    _ => throw new LoweringException(member.Position, "only a node's output can be read with '.'"),
                };
                if (!target.Node.Outputs.TryGetValue(member.Member, out var outputType))
                    throw new LoweringException(member.Position, $"{target.Node.Name} has no output {member.Member}");
                return new Source(target.Id, member.Member, Bind(target, outputType));
            case VariableExpression variable:
                return VariableRead(variable);
            case ReferenceExpression reference:
                return ElementRead(reference);
            case UnaryExpression or BinaryExpression or ConditionalExpression:
                return Operator(value);
            default:
                throw new LoweringException(value.Position, $"{value.GetType().Name} is not lowered yet");
        }
    }

    private PendingNode Pending(string id) => _pending.First(pending => pending.Id == id);

    private Source Whole(PendingNode pending, SourcePosition position)
    {
        var outputs = pending.Node.Outputs;
        if (outputs.Count != 1)
            throw new LoweringException(position, $"{pending.Node.Name} has {outputs.Count} outputs; name the one read with '.'");
        var (name, type) = outputs.First();
        return new Source(pending.Id, name == OwnOperation ? null : name, Bind(pending, type));
    }

    private Source Named(NameExpression name)
    {
        if (_lets.ContainsKey(name.Name))
            return LetSource(name.Name);
        if (_namedSteps.TryGetValue(name.Name, out var step))
            return Whole(step, name.Position);
        throw new LoweringException(name.Position, $"{name.Name} is not lowered yet (a module input)");
    }

    // A let is one node read wherever its name is.
    private Source LetSource(string name)
    {
        if (_letSources.TryGetValue(name, out var known))
            return known;
        var let = _lets[name];
        var source = let.Value is CallExpression call && catalog.FindNode(call.Type.Name, call.Type.Arguments.Count) is { } node && node.Outputs.Count != 1
            ? new Source(NewNode(call, name).Id, null, "")
            : Value(let.Value, null);
        if (let.Value is CallExpression && Pending(source.NodeId) is { Name: null } unnamed)
            Rename(unnamed, name);
        return _letSources[name] = _letSources.TryGetValue(name, out var renamed) ? renamed : source with { NodeId = Pending(source.NodeId).Id };
    }

    private void Rename(PendingNode unnamed, string name)
    {
        var index = _pending.IndexOf(unnamed);
        var named = unnamed with { Id = name, Name = name };
        foreach (var (key, member) in unnamed.Members)
            named.Members[key] = member;
        named.DriveTarget = unnamed.DriveTarget;
        named.DrivesCompanion = unnamed.DrivesCompanion;
        _pending[index] = named;
        for (var wire = 0; wire < _graph.Reads.Count; wire++)
        {
            var read = _graph.Reads[wire];
            if (read.Source == unnamed.Id || read.Target == unnamed.Id)
                _graph.Reads[wire] = read with { Source = read.Source == unnamed.Id ? name : read.Source, Target = read.Target == unnamed.Id ? name : read.Target };
        }

        foreach (var other in _pending.Where(other => other.DrivesCompanion?.NodeId == unnamed.Id))
            other.DrivesCompanion = new CompanionTarget(name, other.DrivesCompanion!.Port);
    }

    private Source Constant(Expression value, string type)
    {
        var family = IsUnmanaged(type) ? "ValueInput" : "ValueObjectInput";
        var pending = Add(Node(family, 1, value.Position), [type]);
        pending.Members["Value"] = new LiteralNodeValue(value, type);
        return new Source(pending.Id, null, type);
    }

    private Source VariableRead(VariableExpression variable)
    {
        var type = VariableType(variable);
        var pending = Add(Node(IsUnmanaged(type) ? "DynamicVariableValueInput" : "DynamicVariableObjectInput", 1, variable.Position), [type]);
        pending.Members["VariableName"] = new GlobalNodeValue(null, "string", new LiteralExpression(LiteralKind.String, variable.Path, variable.Position));
        return new Source(pending.Id, "Value", type);
    }

    private string VariableType(VariableExpression variable) =>
        variable.Type is not null ? TypeText.Format(variable.Type)
        : owner?.Variables.GetValueOrDefault(variable.Path)
        ?? throw new LoweringException(variable.Position, $"${variable.Path} has no type: write $({variable.Path}: Type)");

    // @id reads the element; @id.Member reads the member through a source node, which is also the Variable a write takes.
    private Source ElementRead(ReferenceExpression reference)
    {
        if (reference.Members.Count == 0)
        {
            var elementType = _inputs.TryGetValue(reference.Id, out var input) ? TypeText.Format(input.Type!) : ElementType(reference);
            var pending = elementType == SlotType ? Add(Node("SlotSource", 0, reference.Position), []) : Add(Node("ElementSource", 1, reference.Position), [elementType]);
            pending.Members["Source"] = new GlobalNodeValue(_inputs.ContainsKey(reference.Id) ? null : reference, Bind(pending, pending.Node.References["Source"]));
            return new Source(pending.Id, null, elementType);
        }

        var source = SourceNode(reference);
        return new Source(source.Id, null, Bind(source, source.Node.Outputs.Values.First()));
    }

    private PendingNode SourceNode(ReferenceExpression reference)
    {
        var (isReference, type) = MemberShape(reference);
        var family = isReference ? "ReferenceSource" : IsUnmanaged(type) ? "ValueSource" : "ObjectValueSource";
        var pending = Add(Node(family, 1, reference.Position), [type]);
        pending.Members["Source"] = new GlobalNodeValue(reference, Bind(pending, pending.Node.References["Source"]));
        return pending;
    }

    private (bool IsReference, string Type) MemberShape(ReferenceExpression reference)
    {
        var element = owner?.Elements.GetValueOrDefault(reference.Id) ?? throw new LoweringException(reference.Position, $"{reference} names nothing in the object");
        var name = reference.Members[0];
        if (element is SlotElement)
            return (false, SlotProperties.ReadableType(name) ?? throw new LoweringException(reference.Position, $"a slot has no field {name}"));
        var binding = element switch
        {
            ComponentElement component => component.Component.Binding,
            ExternalElement external => external.Binding,
            _ => null,
        } ?? throw new LoweringException(reference.Position, $"{reference} is not a member of a component the catalog knows");
        var member = binding.Member(name) ?? throw new LoweringException(reference.Position, $"{reference} names no member");
        if (reference.Members.Count > 1)
            throw new LoweringException(reference.Position, $"{reference} reaches into a structure, which a graph does not read yet");
        return member.Kind switch
        {
            MemberKind.Field => (false, member.Type!),
            MemberKind.Reference => (true, member.Target!),
            _ => throw new LoweringException(reference.Position, $"{reference} is a {member.Kind.ToString().ToLowerInvariant()} member, which a graph cannot read"),
        };
    }

    private string ElementType(ReferenceExpression reference) => owner?.Elements.GetValueOrDefault(reference.Id) switch
    {
        SlotElement or ExternalElement { IsSlot: true } => SlotType,
        ComponentElement { Component.Binding: { } binding } => binding.DisplayName,
        ExternalElement { Binding: { } binding } => binding.DisplayName,
        _ => throw new LoweringException(reference.Position, $"{reference} is not an element a graph can read"),
    };

    private Source Operator(Expression expression)
    {
        var resolved = checkResult.Operators?.GetValueOrDefault(expression)
            ?? throw new LoweringException(expression.Position, "the operator has no resolved node; check the file first");
        var pending = Add(resolved.Node, resolved.TypeArguments);
        var operands = expression switch
        {
            BinaryExpression binary => [("A", binary.Left), ("B", binary.Right)],
            UnaryExpression unary => [(resolved.Node.Inputs.Keys.First(), unary.Operand)],
            ConditionalExpression conditional => new List<(string, Expression)> { ("Condition", conditional.Condition), ("OnTrue", conditional.WhenTrue), ("OnFalse", conditional.WhenFalse) },
            _ => throw new LoweringException(expression.Position, "not an operator"),
        };
        foreach (var (port, operand) in operands)
        {
            var type = Bind(pending, resolved.Node.Inputs[port]);
            Wire(Value(operand, type), pending.Id, port, type);
        }

        return new Source(pending.Id, null, resolved.ResultType ?? "");
    }

    private (PendingNode Node, string Output) Entry(Expression entry)
    {
        if (entry is not MemberExpression member)
            throw new LoweringException(entry.Position, "an entry is Node(...).Output or name.Output");
        var node = member.Target switch
        {
            CallExpression call => NewNode(call, null),
            NameExpression name when _namedSteps.TryGetValue(name.Name, out var step) => step,
            NameExpression name when _lets.ContainsKey(name.Name) => Pending(LetSource(name.Name).NodeId),
            _ => throw new LoweringException(entry.Position, "an entry is Node(...).Output or name.Output"),
        };
        return (node, member.Member);
    }

    // Steps one after another continue from the previous step's Next, its only impulse output, or a write's success.
    private void Steps(IReadOnlyList<Step> steps, string fromNode, string? fromPort)
    {
        foreach (var step in steps)
        {
            if (fromPort is null)
                throw new LoweringException(step.Position, "the step before this one has no impulse output that continues the chain");
            (fromNode, fromPort) = Step(step, fromNode, fromPort);
        }
    }

    private (string Node, string? Port) Step(Step step, string fromNode, string fromPort)
    {
        switch (step)
        {
            case NodeStep nodeStep:
                var pending = nodeStep.Name is { } name ? _namedSteps[name] : NewNode(nodeStep.Call, null);
                Fire(fromNode, fromPort, pending, nodeStep.Via, step.Position);
                foreach (var block in nodeStep.Outputs)
                    Steps(block.Steps, pending.Id, block.Output);
                return (pending.Id, Continuation(pending.Node));
            case WriteStep write:
                var writer = Write(write);
                Fire(fromNode, fromPort, writer, null, step.Position);
                return (writer.Id, Continuation(writer.Node));
            case IfStep branch:
                var test = Add(Node("If", 0, step.Position), []);
                Wire(Value(branch.Condition, "bool"), test.Id, "Condition", "bool");
                Fire(fromNode, fromPort, test, null, step.Position);
                Steps(branch.Then, test.Id, "OnTrue");
                if (branch.Else is not null)
                    Steps(branch.Else, test.Id, "OnFalse");
                return (test.Id, null);
            case FireStep fire:
                var target = _namedSteps.GetValueOrDefault(fire.Name) ?? throw new LoweringException(step.Position, $"{fire.Name} is not a named step");
                Fire(fromNode, fromPort, target, fire.Via, step.Position);
                return (fromNode, null);
            default:
                throw new LoweringException(step.Position, $"{step.GetType().Name} is not lowered yet (module outputs)");
        }
    }

    private void Fire(string fromNode, string fromPort, PendingNode target, string? via, SourcePosition position)
    {
        var operation = via ?? target.Node.Operations.FirstOrDefault()
            ?? throw new LoweringException(position, $"{target.Node.Name} has no impulse input");
        _graph.Impulses.Add(new ImpulseWire(fromNode, fromPort, target.Id, ImpulseKind.Other, true, false, operation == OwnOperation ? null : operation));
    }

    private static string? Continuation(CatalogNode node)
    {
        if (node.ImpulseOutputs.Contains(NextOutput))
            return NextOutput;
        if (node.ImpulseOutputs.Count == 1)
            return node.ImpulseOutputs[0];
        return SuccessOutputs.FirstOrDefault(node.ImpulseOutputs.Contains);
    }

    private PendingNode Write(WriteStep write)
    {
        switch (write.Target)
        {
            case VariableExpression variable:
                var type = VariableType(variable);
                var dynamicWrite = Add(Node(IsUnmanaged(type) ? "WriteDynamicValueVariable" : "WriteDynamicObjectVariable", 1, write.Position), [type]);
                Wire(Constant(new LiteralExpression(LiteralKind.String, variable.Path, variable.Position), "string"), dynamicWrite.Id, "Path", "string");
                Wire(Value(write.Value, type), dynamicWrite.Id, "Value", type);
                return dynamicWrite;
            case ReferenceExpression field:
                var source = SourceNode(field);
                var fieldType = MemberShape(field).Type;
                return VariableWrite(Whole(source, field.Position) with { Type = fieldType }, write.Value, fieldType, write.Position);
            case NameExpression store:
                var stored = Named(store);
                return VariableWrite(stored, write.Value, stored.Type, write.Position);
            default:
                throw new LoweringException(write.Position, "a write takes a variable, a field or a store");
        }
    }

    private PendingNode VariableWrite(Source variable, Expression value, string type, SourcePosition position)
    {
        var writer = Add(Node(IsUnmanaged(type) ? "ValueWrite" : "ObjectWrite", 1, position), [type]);
        var variablePort = Bind(writer, writer.Node.References["Variable"]);
        _graph.Reads.Add(new DataWire(variable.NodeId, variable.Output, writer.Id, "Variable", InputKind.Other, variablePort, InputShape.Reference));
        Wire(Value(value, type), writer.Id, "Value", type);
        return writer;
    }

    private void Drive(DriveItem drive)
    {
        var (isReference, type) = MemberShape(drive.Target);
        var (family, port) = isReference ? ("ReferenceDrive", "Target") : IsUnmanaged(type) ? ("ValueFieldDrive", "Value") : ("ObjectFieldDrive", "Value");
        var driver = Add(Node(family, 1, drive.Position), [type]);
        driver.DriveTarget = drive.Target;
        _graph.Driven.Add(driver.Id);
        Wire(Value(drive.Value, type), driver.Id, port, type);
    }

    private CatalogNode Node(string family, int arguments, SourcePosition position) =>
        catalog.FindNode(family, arguments) ?? throw new LoweringException(position, $"the catalog has no node {family} with {arguments} type argument(s)");

    private static string DisplayType(CatalogNode node, IReadOnlyList<string> arguments) =>
        arguments.Count == 0 ? Catalog.KeyBaseName(node.Name) : $"{Catalog.KeyBaseName(node.Name)}<{string.Join(",", arguments)}>";

    // ProtoFluxNodeVisual: inputs and operations on the left, outputs and impulse outputs on the right, a row per
    // global port below, and a ValueInput's value fields as its content.
    private static PanelSize Panel(PendingNode pending)
    {
        var node = pending.Node;
        var content = node.Members.ContainsKey("Value") && pending.Arguments.Count == 1 ? NodePanel.ContentUnits(Fields(pending.Arguments[0])) : 0;
        return NodePanel.Size(NodePanel.DefaultWidthUnits, true, node.Inputs.Count + node.Operations.Count, node.Outputs.Count + node.ImpulseOutputs.Count,
            node.References.Count, content);
    }

    private static int Fields(string type)
    {
        if (type is "colorX" or "color" or "color32")
            return 4;
        if (type is "floatQ" or "doubleQ")
            return 3;
        var last = type[^1];
        return char.IsAsciiDigit(last) && type.Length > 1 && !type.Contains('x') ? last - '0' : 1;
    }

    private bool IsUnmanaged(string type) =>
        !ObjectValueTypes.Contains(type.TrimEnd('?')) && !type.EndsWith('?') && ValueShapes.IsValueTypeName(type, catalog);

    private bool IsReferenceType(string type) => !ValueShapes.IsValueTypeName(type, catalog) && !ObjectValueTypes.Contains(type);

    private static bool IsNodeReference(string type) => type.StartsWith("IVariable<", StringComparison.Ordinal);

    private static bool IsNull(Expression value) => value is LiteralExpression { Kind: LiteralKind.Null };

    private static bool IsConstant(Expression value) => value is LiteralExpression || value is UnaryExpression { Operator: "-", Operand: LiteralExpression };

    private static bool IsConstructor(CallExpression call) => call.Type.Arguments.Count == 0 && call.Arguments.All(argument => argument.Name is null);

    private static string LiteralType(LiteralExpression literal) => literal.Kind switch
    {
        LiteralKind.Boolean => "bool",
        LiteralKind.Integer => "int",
        LiteralKind.Number => "float",
        _ => "string",
    };
}
