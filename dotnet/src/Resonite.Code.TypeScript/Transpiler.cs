using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

public sealed record TranspileFinding(string Code, TsPosition Position, string Message)
{
    public override string ToString() => $"{Position}: {Code}: {Message}";
}

/// <summary>The Resonite Code written for a TypeScript file, or the refusals that stopped it. LineSources[n] is the
/// TypeScript position the Resonite Code line n + 1 came from.</summary>
public sealed record TranspileResult(string? Rcode, IReadOnlyList<TranspileFinding> Findings, IReadOnlyList<TsPosition> LineSources)
{
    public bool Succeeded => Rcode is not null;

    public TsPosition SourceOf(int rcodeLine) =>
        LineSources.Count == 0 ? new TsPosition(1, 1) : LineSources[Math.Clamp(rcodeLine - 1, 0, LineSources.Count - 1)];
}

/// <summary>Turns a file of the TypeScript subset into Resonite Code. Objects are written flat: `object(...)` makes one,
/// and `x.slot`, `x.add`, `x.space`, `x.variable`, `x.external` and `x.graph` add to the object or slot `x`. Graphs and
/// module bodies are graph text: node calls, `when`, `drive`, `runs`, writes. What ProtoFlux has no way to say is refused
/// with a RefusalCodes code at its place; everything else goes to the checker.</summary>
public static partial class Transpiler
{
    public static TranspileResult Transpile(string source)
    {
        TsProgram program;
        try
        {
            program = TsParser.Parse(source);
        }
        catch (TsSyntaxException exception)
        {
            return new TranspileResult(null, [new TranspileFinding(RefusalCodes.Syntax, exception.Position, exception.Message)], []);
        }
        var session = new Session();
        session.Run(program);
        var findings = session.Findings.OrderBy(finding => finding.Position.Line).ThenBy(finding => finding.Position.Column).ToList();
        return findings.Count > 0
            ? new TranspileResult(null, findings, [])
            : new TranspileResult(session.Writer.Text, [], session.Writer.LineSources);
    }

    private enum ElementKind
    {
        Object,
        Slot,
        Component,
        Space,
        Variable,
        External,
        Graph,
    }

    private sealed class ObjectBuild(string name, string? id, TsPosition position, IReadOnlyList<string> comments)
    {
        public string Name { get; } = name;
        public string? Id { get; } = id;
        public TsPosition Position { get; } = position;
        public IReadOnlyList<string> Comments { get; } = comments;
        public SlotBuild Root { get; set; } = null!;
        public Dictionary<string, ElementKind> Elements { get; } = new(StringComparer.Ordinal);
    }

    private sealed class SlotBuild(ObjectBuild owner, string name, string? id, TsPosition position)
    {
        public ObjectBuild Owner { get; } = owner;
        public string Name { get; } = name;
        public string? Id { get; } = id;
        public TsPosition Position { get; } = position;
        public List<SlotEntry> Entries { get; } = [];
    }

    private abstract record SlotEntry(TsPosition Position, IReadOnlyList<string> Comments);

    private sealed record PropertyEntry(string Name, TsExpression Value, TsPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record ComponentEntry(string Type, string? Id, TsObject? Members, TsPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record ChildEntry(SlotBuild Slot, TsObject? Properties, TsPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record SpaceEntry(string Name, string? Id, TsPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record VariableEntry(string Path, string Type, TsExpression? Value, string? Id, TsPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record ExternalEntry(string Id, string Type, string Path, TsObject? Where, TsExpression? Index, TsPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record GraphEntry(string Name, string? Id, TsFunctionExpression Body, TsPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private abstract record TopItem;

    private sealed record ObjectTop(ObjectBuild Object) : TopItem;

    private sealed record GraphTop(GraphEntry Graph) : TopItem;

    private sealed record ModuleTop(TsFunctionDeclaration Function, IReadOnlyList<string> Comments) : TopItem;

    private sealed partial class Session
    {
        public RcodeWriter Writer { get; } = new();

        public List<TranspileFinding> Findings { get; } = [];

        private readonly List<TopItem> _top = [];

        // A top-level const that names an object or one of its slots, components, variables, spaces, externals or graphs.
        private readonly Dictionary<string, (ObjectBuild Object, SlotBuild? Slot, ElementKind Kind)> _bindings = new(StringComparer.Ordinal);

        private readonly Dictionary<string, TsFunctionDeclaration> _modules = new(StringComparer.Ordinal);

        public void Refuse(string code, TsPosition position, string message) => Findings.Add(new TranspileFinding(code, position, message));

        public void Run(TsProgram program)
        {
            foreach (var statement in program.Statements)
            {
                if (statement is TsFunctionDeclaration function)
                {
                    if (!_modules.TryAdd(function.Name, function))
                        Refuse(RefusalCodes.UnsupportedSyntax, function.Position, $"the module {function.Name} is declared twice");
                }
            }
            foreach (var statement in program.Statements)
                CollectTop(statement);
            CheckRecursion();

            bool first = true;
            foreach (var item in _top)
            {
                if (!first)
                    Writer.BlankLine(new TsPosition(1, 1));
                first = false;
                switch (item)
                {
                    case ObjectTop objectTop:
                        WriteObject(objectTop.Object);
                        break;
                    case GraphTop graphTop:
                        WriteGraph(graphTop.Graph, null);
                        break;
                    case ModuleTop moduleTop:
                        WriteModule(moduleTop.Function, moduleTop.Comments);
                        break;
                }
            }
        }

        private void CollectTop(TsStatement statement)
        {
            switch (statement)
            {
                case TsImport or TsEmpty:
                    return;
                case TsFunctionDeclaration function:
                    _top.Add(new ModuleTop(function, function.Comments));
                    return;
                case TsRefusedStatement refused:
                    RefuseStatement(refused);
                    return;
                case TsVariableStatement variables:
                    foreach (var declarator in variables.Declarators)
                    {
                        if (declarator.Pattern is not null)
                        {
                            Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, $"{declarator.Pattern} is not in the subset");
                            continue;
                        }
                        if (variables.Kind != "const")
                        {
                            Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, $"'{variables.Kind}' at the top of a file: an object's ids are consts");
                            continue;
                        }
                        if (declarator.Value is null)
                        {
                            Refuse(RefusalCodes.UnsupportedSyntax, declarator.Position, $"the const {declarator.Name} has no value");
                            continue;
                        }
                        CollectTopExpression(declarator.Value, declarator.Name, variables.Comments, declarator.Position);
                    }
                    return;
                case TsExpressionStatement expressionStatement:
                    CollectTopExpression(expressionStatement.Expression, null, statement.Comments, statement.Position);
                    return;
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, $"{Describe(statement)} at the top of a file: a file holds objects, graphs and modules");
                    return;
            }
        }

        private void RefuseStatement(TsRefusedStatement refused) =>
            Refuse(refused.Code, refused.Position, refused.Code switch
            {
                RefusalCodes.UnboundedLoop => $"{refused.Construct}: ProtoFlux has no loop without a count; a counted for (let i = 0; i < n; i++) becomes a For node",
                RefusalCodes.Exception => $"{refused.Construct}: ProtoFlux has no exceptions",
                _ => $"{refused.Construct} is not in the subset",
            });

        private static string Describe(TsStatement statement) => statement switch
        {
            TsIf => "if",
            TsFor => "for",
            TsReturn => "return",
            TsBlock => "a block",
            _ => "this statement",
        };

        private bool CheckId(string? id, TsPosition position)
        {
            if (id is null)
                return true;
            if (RcodeLexical.IsKeyword(id))
            {
                Refuse(RefusalCodes.ReservedName, position, $"'{id}' is a Resonite Code keyword and cannot name an element; rename it");
                return false;
            }
            return true;
        }

        private void CollectTopExpression(TsExpression expression, string? id, IReadOnlyList<string> comments, TsPosition position)
        {
            if (expression is TsAssignment { Operator: "=", Target: TsMember { Target: TsIdentifier receiverName } member } assignment)
            {
                // door.Position = float3(...): a slot property.
                if (_bindings.TryGetValue(receiverName.Name, out var target) && target.Slot is not null && id is null)
                {
                    target.Slot.Entries.Add(new PropertyEntry(member.Name, assignment.Value, position, comments));
                    return;
                }
                Refuse(RefusalCodes.UnknownReceiver, receiverName.Position, $"{receiverName.Name} is not an object or slot declared above");
                return;
            }
            if (expression is not TsCall call)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, "a file holds objects, graphs and modules: object(...), graph(...), x.slot(...), x.add(...) and function declarations");
                return;
            }
            if (call.Callee is TsIdentifier { Name: "object" })
            {
                CollectObject(call, id, comments, position);
                return;
            }
            if (call.Callee is TsIdentifier { Name: "graph" })
            {
                var graph = ReadGraphCall(call, id, comments);
                if (graph is not null)
                    _top.Add(new GraphTop(graph));
                return;
            }
            if (call.Callee is TsMember receiverCall)
            {
                var receiver = ResolveReceiver(receiverCall.Target);
                if (receiver is null)
                    return;
                AddToSlot(receiver, receiverCall.Name, call, id, comments, position);
                return;
            }
            Refuse(RefusalCodes.UnsupportedSyntax, position, "a file holds objects, graphs and modules: object(...), graph(...), x.slot(...), x.add(...) and function declarations");
        }

        private void CollectObject(TsCall call, string? id, IReadOnlyList<string> comments, TsPosition position)
        {
            if (call.Arguments.Count is < 1 or > 2 || call.Arguments[0] is not TsString name)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, "object takes a name string and an optional object of slot properties: object(\"Door\", { Position: ... })");
                return;
            }
            if (!CheckId(id, position))
                return;
            var build = new ObjectBuild(name.Value, id, position, comments);
            build.Root = new SlotBuild(build, name.Value, id, position);
            if (call.Arguments.Count == 2)
                AddProperties(build.Root, call.Arguments[1], position);
            if (id is not null)
            {
                build.Elements[id] = ElementKind.Object;
                _bindings[id] = (build, build.Root, ElementKind.Object);
            }
            _top.Add(new ObjectTop(build));
        }

        private void AddProperties(SlotBuild slot, TsExpression properties, TsPosition position)
        {
            if (properties is not TsObject literal)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, properties.Position, "slot properties are an object literal: { Position: float3(0, 1, 0) }");
                return;
            }
            foreach (var property in literal.Properties)
            {
                if (ReadPropertyValue(property) is { } value)
                    slot.Entries.Add(new PropertyEntry(property.Key!, value, property.Position, []));
            }
            _ = position;
        }

        /// <summary>The value of a `Key: value` property, refusing computed keys, spreads and methods.</summary>
        private TsExpression? ReadPropertyValue(TsProperty property)
        {
            switch (property.Kind)
            {
                case TsPropertyKind.Value or TsPropertyKind.Shorthand:
                    if (RcodeLexical.IsKeyword(property.Key!) || !RcodeLexical.IsIdentifier(property.Key!))
                    {
                        Refuse(RcodeLexical.IsKeyword(property.Key!) ? RefusalCodes.ReservedName : RefusalCodes.UnsupportedSyntax, property.Position,
                            $"'{property.Key}' cannot name a member or port in Resonite Code");
                        return null;
                    }
                    return property.Value;
                case TsPropertyKind.Computed:
                    Refuse(RefusalCodes.DynamicProperty, property.Position, "a computed property name: members and ports are named when the object is built");
                    return null;
                case TsPropertyKind.Spread:
                    Refuse(RefusalCodes.UnsupportedSyntax, property.Position, "a spread in an object literal is not in the subset");
                    return null;
                default:
                    Refuse(RefusalCodes.Closure, property.Position, $"the method {property.Key}: ProtoFlux has no value that is a function");
                    return null;
            }
        }

        private SlotBuild? ResolveReceiver(TsExpression receiver)
        {
            switch (receiver)
            {
                case TsIdentifier identifier when _bindings.TryGetValue(identifier.Name, out var bound):
                    if (bound.Slot is not null)
                        return bound.Slot;
                    Refuse(RefusalCodes.UnknownReceiver, identifier.Position, $"{identifier.Name} is a {bound.Kind.ToString().ToLowerInvariant()}, and only an object or a slot holds things");
                    return null;
                case TsIdentifier identifier:
                    Refuse(RefusalCodes.UnknownReceiver, identifier.Position, $"{identifier.Name} is not an object or slot declared above");
                    return null;
                case TsCall { Callee: TsMember { Name: "slot" } inner } chained:
                {
                    // door.slot("Logic").graph(...): a slot with no id of its own.
                    var parent = ResolveReceiver(inner.Target);
                    if (parent is null)
                        return null;
                    return AddSlot(parent, chained, null, [], chained.Position);
                }
                default:
                    Refuse(RefusalCodes.UnknownReceiver, receiver.Position, "only an object or slot const, or a .slot(...) call, can hold things");
                    return null;
            }
        }

        private void Bind(SlotBuild slot, string? id, ElementKind kind, SlotBuild? asSlot, TsPosition position)
        {
            if (id is null)
                return;
            if (_bindings.ContainsKey(id))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, $"the const {id} is declared twice");
                return;
            }
            slot.Owner.Elements[id] = kind;
            _bindings[id] = (slot.Owner, asSlot, kind);
        }

        private void AddToSlot(SlotBuild slot, string method, TsCall call, string? id, IReadOnlyList<string> comments, TsPosition position)
        {
            if (!CheckId(id, position))
                return;
            var arguments = call.Arguments;
            switch (method)
            {
                case "slot":
                    AddSlot(slot, call, id, comments, position);
                    return;
                case "add":
                {
                    if (arguments.Count is < 1 or > 2 || TypeOfValue(arguments[0]) is not { } type)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, position, "add takes a component type and an optional object of members: x.add(BoxMesh, { Size: float3(1, 1, 1) })");
                        return;
                    }
                    TsObject? members = null;
                    if (arguments.Count == 2)
                    {
                        members = arguments[1] as TsObject;
                        if (members is null)
                        {
                            Refuse(RefusalCodes.UnsupportedSyntax, arguments[1].Position, "a component's members are an object literal");
                            return;
                        }
                    }
                    slot.Entries.Add(new ComponentEntry(type, id, members, position, comments));
                    Bind(slot, id, ElementKind.Component, null, position);
                    return;
                }
                case "space":
                    if (arguments.Count != 1 || arguments[0] is not TsString spaceName)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, position, "space takes its name as a string: x.space(\"Door\")");
                        return;
                    }
                    slot.Entries.Add(new SpaceEntry(spaceName.Value, id, position, comments));
                    Bind(slot, id, ElementKind.Space, null, position);
                    return;
                case "variable":
                {
                    if (call.TypeArguments.Count != 1 || arguments.Count is < 1 or > 2 || arguments[0] is not TsString path)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, position, "variable takes its type and path, and an optional value: x.variable<bool>(\"Door/IsOpen\", false)");
                        return;
                    }
                    var variableType = TypeText(call.TypeArguments[0]);
                    if (variableType is null)
                        return;
                    slot.Entries.Add(new VariableEntry(path.Value, variableType, arguments.Count == 2 ? arguments[1] : null, id, position, comments));
                    Bind(slot, id, ElementKind.Variable, null, position);
                    return;
                }
                case "external":
                {
                    if (id is null || arguments.Count is < 2 or > 4 || TypeOfValue(arguments[0]) is not { } externalType || arguments[1] is not TsString externalPath)
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, position, "an external is a const: const font = x.external(FontChain, \"Root/Assets\", { where }, index)");
                        return;
                    }
                    if (slot != slot.Owner.Root)
                    {
                        Refuse(RefusalCodes.UnknownReceiver, position, "an external belongs to the object itself, not one of its slots");
                        return;
                    }
                    TsObject? where = null;
                    TsExpression? index = null;
                    if (arguments.Count >= 3)
                    {
                        if (arguments[2] is TsObject whereObject)
                            where = whereObject;
                        else if (arguments[2] is not TsKeywordLiteral { Word: "null" or "undefined" })
                            index = arguments[2];
                    }
                    if (arguments.Count == 4)
                        index = arguments[3];
                    slot.Entries.Add(new ExternalEntry(id, externalType, externalPath.Value, where, index, position, comments));
                    Bind(slot, id, ElementKind.External, null, position);
                    return;
                }
                case "graph":
                {
                    var graph = ReadGraphCall(call, id, comments);
                    if (graph is null)
                        return;
                    slot.Entries.Add(graph);
                    Bind(slot, id, ElementKind.Graph, null, position);
                    return;
                }
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, position, $"an object or slot has no method {method}: slot, add, space, variable, external, graph");
                    return;
            }
        }

        private SlotBuild? AddSlot(SlotBuild parent, TsCall call, string? id, IReadOnlyList<string> comments, TsPosition position)
        {
            if (call.Arguments.Count is < 1 or > 2 || call.Arguments[0] is not TsString name)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, "slot takes a name string and an optional object of slot properties: x.slot(\"Panel\", { Position: ... })");
                return null;
            }
            var child = new SlotBuild(parent.Owner, name.Value, id, position);
            if (call.Arguments.Count == 2)
                AddProperties(child, call.Arguments[1], position);
            parent.Entries.Add(new ChildEntry(child, null, position, comments));
            Bind(parent, id, ElementKind.Slot, child, position);
            return child;
        }

        private GraphEntry? ReadGraphCall(TsCall call, string? id, IReadOnlyList<string> comments)
        {
            if (!CheckId(id, call.Position))
                return null;
            if (call.Arguments.Count != 2 || call.Arguments[0] is not TsString name || call.Arguments[1] is not TsFunctionExpression body)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, "graph takes a name string and its body: graph(\"Logic\", () => { ... })");
                return null;
            }
            if (!IsBodyFunction(body, "a graph body"))
                return null;
            return new GraphEntry(name.Value, id, body, call.Position, comments);
        }

        /// <summary>The one place a function may be written: `() => { ... }` as the body of a graph, a when or an output
        /// block. It takes nothing and is run once, when the graph is built; anything else is a closure.</summary>
        private bool IsBodyFunction(TsFunctionExpression function, string what)
        {
            if (function.Parameters.Count > 0)
            {
                Refuse(RefusalCodes.Closure, function.Position, $"{what} takes no parameters: ProtoFlux has no value that is a function");
                return false;
            }
            if (function.Async)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, function.Position, $"{what} cannot be async");
                return false;
            }
            if (function.Body is null)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, function.Position, $"{what} is a block: () => {{ ... }}");
                return false;
            }
            return true;
        }

        /// <summary>A component or external type named as a value: BoxMesh, ValueField&lt;int&gt;.</summary>
        private string? TypeOfValue(TsExpression expression)
        {
            switch (expression)
            {
                case TsIdentifier identifier:
                    return identifier.Name;
                case TsInstantiation { Target: TsIdentifier generic } instantiation:
                {
                    var arguments = instantiation.TypeArguments.Select(TypeText).ToList();
                    return arguments.Any(argument => argument is null) ? null : $"{generic.Name}<{string.Join(", ", arguments)}>";
                }
                default:
                    return null;
            }
        }

        /// <summary>A type annotation as Resonite Code writes it: `T | null` is `T?`.</summary>
        private string? TypeText(TsType type)
        {
            switch (type)
            {
                case TsNamedType named:
                {
                    if (named.Name.Contains('.', StringComparison.Ordinal))
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, named.Position, $"the qualified type {named.Name}: write the type's own name");
                        return null;
                    }
                    if (named.Arguments.Count == 0)
                        return named.Name;
                    var arguments = named.Arguments.Select(TypeText).ToList();
                    return arguments.Any(argument => argument is null) ? null : $"{named.Name}<{string.Join(", ", arguments)}>";
                }
                case TsUnionType union:
                {
                    var options = union.Options.Where(option => option is not TsNamedType { Name: "null" or "undefined" }).ToList();
                    if (options.Count == 1 && union.Options.Count == 2)
                    {
                        var inner = TypeText(options[0]);
                        return inner is null ? null : inner + "?";
                    }
                    Refuse(RefusalCodes.UnsupportedSyntax, union.Position, "a union type: only T | null is written, as T?");
                    return null;
                }
                case TsArrayType array:
                    Refuse(RefusalCodes.UnsupportedSyntax, array.Position, "an array type: name the engine's collection type");
                    return null;
                case TsObjectType objectType:
                    Refuse(RefusalCodes.UnsupportedSyntax, objectType.Position, "an object type: only a module's return type lists members");
                    return null;
                case TsUnsupportedType unsupported:
                    Refuse(unsupported.Construct == "function type" ? RefusalCodes.Closure : RefusalCodes.UnsupportedSyntax, unsupported.Position,
                        $"a {unsupported.Construct} is not in the subset");
                    return null;
                default:
                    return null;
            }
        }
    }
}
