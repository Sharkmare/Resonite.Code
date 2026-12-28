using Resonite.Code.Syntax;

namespace Resonite.Code.Scripting;

public sealed record TranspileFinding(string Code, ScriptPosition Position, string Message)
{
    public override string ToString() => $"{Position}: {Code}: {Message}";
}

// LineSources[n] is the source position Resonite Code line n + 1 came from.
public sealed record TranspileResult(string? Rcode, IReadOnlyList<TranspileFinding> Findings, IReadOnlyList<ScriptPosition> LineSources, IReadOnlyList<OperatorUse> Operators)
{
    public bool Succeeded => Rcode is not null;

    public ScriptPosition SourceOf(int rcodeLine) =>
        LineSources.Count == 0 ? new ScriptPosition(1, 1) : LineSources[Math.Clamp(rcodeLine - 1, 0, LineSources.Count - 1)];
}

// Each id is a top-level name, because .rcode ids are object-wide.
public static partial class ScriptTranspiler
{
    public static TranspileResult Transpile(string source, ScriptLanguage language)
    {
        ScriptProgram program;
        try
        {
            program = language.Parse(source);
        }
        catch (ScriptSyntaxException exception)
        {
            return new TranspileResult(null, [new TranspileFinding(RefusalCodes.Syntax, exception.Position, exception.Message)], [], []);
        }
        var session = new Session(language.Wording);
        session.Run(program);
        var findings = session.Findings.OrderBy(finding => finding.Position.Line).ThenBy(finding => finding.Position.Column).ToList();
        return findings.Count > 0
            ? new TranspileResult(null, findings, [], [])
            : new TranspileResult(session.Writer.Text, [], session.Writer.LineSources, session.Writer.Operators);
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

    private sealed class ObjectBuild(string name, string? id, ScriptPosition position, IReadOnlyList<string> comments)
    {
        public string Name { get; } = name;
        public string? Id { get; } = id;
        public ScriptPosition Position { get; } = position;
        public IReadOnlyList<string> Comments { get; } = comments;
        public SlotBuild Root { get; set; } = null!;
        public Dictionary<string, ElementKind> Elements { get; } = new(StringComparer.Ordinal);
    }

    private sealed class SlotBuild(ObjectBuild owner, string name, string? id)
    {
        public ObjectBuild Owner { get; } = owner;
        public string Name { get; } = name;
        public string? Id { get; } = id;
        public List<SlotEntry> Entries { get; } = [];
    }

    private abstract record SlotEntry(ScriptPosition Position, IReadOnlyList<string> Comments);

    private sealed record PropertyEntry(string Name, ScriptExpression Value, ScriptPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record ComponentEntry(string Type, string? Id, ScriptObject? Members, ScriptPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record ChildEntry(SlotBuild Slot, ScriptPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record SpaceEntry(string Name, string? Id, ScriptPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record VariableEntry(string Path, string Type, ScriptExpression? Value, string? Id, ScriptPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record ExternalEntry(string Id, string Type, string Path, ScriptObject? Where, ScriptExpression? Index, ScriptPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private sealed record GraphEntry(string Name, string? Id, ScriptFunctionExpression Body, ScriptPosition Position, IReadOnlyList<string> Comments) : SlotEntry(Position, Comments);

    private abstract record TopItem;

    private sealed record ObjectTop(ObjectBuild Object) : TopItem;

    private sealed record GraphTop(GraphEntry Graph) : TopItem;

    private sealed record ModuleTop(ScriptFunctionDeclaration Function, IReadOnlyList<string> Comments) : TopItem;

    private sealed partial class Session(ScriptWording wording)
    {
        private ScriptWording Words { get; } = wording;

        public RcodeWriter Writer { get; } = new();

        public List<TranspileFinding> Findings { get; } = [];

        private readonly List<TopItem> _top = [];

        private readonly Dictionary<string, (ObjectBuild Object, SlotBuild? Slot, ElementKind Kind)> _bindings = new(StringComparer.Ordinal);

        private readonly Dictionary<string, ScriptFunctionDeclaration> _modules = new(StringComparer.Ordinal);

        public void Refuse(string code, ScriptPosition position, string message) => Findings.Add(new TranspileFinding(code, position, message));

        public void Run(ScriptProgram program)
        {
            foreach (var statement in program.Statements)
            {
                if (statement is ScriptFunctionDeclaration function)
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
                    Writer.BlankLine(new ScriptPosition(1, 1));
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

        private void CollectTop(ScriptStatement statement)
        {
            switch (statement)
            {
                case ScriptImport or ScriptEmpty:
                    return;
                case ScriptFunctionDeclaration function:
                    _top.Add(new ModuleTop(function, function.Comments));
                    return;
                case ScriptRefusedStatement refused:
                    RefuseStatement(refused);
                    return;
                case ScriptVariableStatement variables:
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
                case ScriptExpressionStatement expressionStatement:
                    CollectTopExpression(expressionStatement.Expression, null, statement.Comments, statement.Position);
                    return;
                default:
                    Refuse(RefusalCodes.UnsupportedSyntax, statement.Position, $"{Describe(statement)} at the top of a file: a file holds objects, graphs and modules");
                    return;
            }
        }

        private void RefuseStatement(ScriptRefusedStatement refused) =>
            Refuse(refused.Code, refused.Position, refused.Code switch
            {
                RefusalCodes.UnboundedLoop => Words.UnboundedLoop(refused.Construct),
                RefusalCodes.Exception => $"{refused.Construct}: ProtoFlux has no exceptions",
                _ => $"{refused.Construct} is not in the subset",
            });

        private static string Describe(ScriptStatement statement) => statement switch
        {
            ScriptIf => "if",
            ScriptFor => "for",
            ScriptReturn => "return",
            ScriptBlock => "a block",
            _ => "this statement",
        };

        private bool CheckId(string? id, ScriptPosition position)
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

        private void CollectTopExpression(ScriptExpression expression, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            if (expression is ScriptAssignment { Operator: "=", Target: ScriptMember { Target: ScriptIdentifier receiverName } member } assignment)
            {
                if (_bindings.TryGetValue(receiverName.Name, out var target) && target.Slot is not null && id is null)
                {
                    target.Slot.Entries.Add(new PropertyEntry(member.Name, assignment.Value, position, comments));
                    return;
                }
                Refuse(RefusalCodes.UnknownReceiver, receiverName.Position, $"{receiverName.Name} is not an object or slot declared above");
                return;
            }
            if (expression is not ScriptCall call)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.FileHolds);
                return;
            }
            if (call.Callee is ScriptIdentifier { Name: "object" })
            {
                CollectObject(call, id, comments, position);
                return;
            }
            if (call.Callee is ScriptIdentifier { Name: "graph" })
            {
                var graph = ReadGraphCall(call, id, comments);
                if (graph is not null)
                    _top.Add(new GraphTop(graph));
                return;
            }
            if (call.Callee is ScriptMember receiverCall)
            {
                var receiver = ResolveReceiver(receiverCall.Target);
                if (receiver is null)
                    return;
                AddToSlot(receiver, receiverCall.Name, call, id, comments, position);
                return;
            }
            Refuse(RefusalCodes.UnsupportedSyntax, position, Words.FileHolds);
        }

        private void CollectObject(ScriptCall call, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            if (call.Arguments.Count is < 1 or > 2 || call.Arguments[0] is not ScriptString name)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.ObjectUsage);
                return;
            }
            if (!CheckId(id, position))
                return;
            var build = new ObjectBuild(name.Value, id, position, comments);
            build.Root = new SlotBuild(build, name.Value, id);
            if (call.Arguments.Count == 2)
                AddProperties(build.Root, call.Arguments[1]);
            if (id is not null)
            {
                build.Elements[id] = ElementKind.Object;
                _bindings[id] = (build, build.Root, ElementKind.Object);
            }
            _top.Add(new ObjectTop(build));
        }

        private void AddProperties(SlotBuild slot, ScriptExpression properties)
        {
            if (properties is not ScriptObject literal)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, properties.Position, Words.PropertiesUsage);
                return;
            }
            foreach (var property in literal.Properties)
            {
                if (ReadPropertyValue(property) is { } value)
                    slot.Entries.Add(new PropertyEntry(property.Key!, value, property.Position, []));
            }
        }

        private ScriptExpression? ReadPropertyValue(ScriptProperty property)
        {
            switch (property.Kind)
            {
                case ScriptPropertyKind.Value or ScriptPropertyKind.Shorthand:
                    return CheckWord(property.Key!, property.Position, "cannot name a member or port") ? property.Value : null;
                case ScriptPropertyKind.Computed:
                    Refuse(RefusalCodes.DynamicProperty, property.Position, "a computed property name: members and ports are named when the object is built");
                    return null;
                case ScriptPropertyKind.Spread:
                    Refuse(RefusalCodes.UnsupportedSyntax, property.Position, "a spread in an object literal is not in the subset");
                    return null;
                default:
                    Refuse(RefusalCodes.Closure, property.Position, $"the method {property.Key}: ProtoFlux has no value that is a function");
                    return null;
            }
        }

        private bool CheckWord(string word, ScriptPosition position, string complaint)
        {
            if (!RcodeLexical.IsKeyword(word) && Lexer.IsWord(word))
                return true;
            Refuse(RcodeLexical.IsKeyword(word) ? RefusalCodes.ReservedName : RefusalCodes.UnsupportedSyntax, position, $"'{word}' {complaint} in Resonite Code");
            return false;
        }

        private SlotBuild? ResolveReceiver(ScriptExpression receiver)
        {
            switch (receiver)
            {
                case ScriptIdentifier identifier when _bindings.TryGetValue(identifier.Name, out var bound):
                    if (bound.Slot is not null)
                        return bound.Slot;
                    Refuse(RefusalCodes.UnknownReceiver, identifier.Position, $"{identifier.Name} is a {bound.Kind.ToString().ToLowerInvariant()}, and only an object or a slot holds things");
                    return null;
                case ScriptIdentifier identifier:
                    Refuse(RefusalCodes.UnknownReceiver, identifier.Position, $"{identifier.Name} is not an object or slot declared above");
                    return null;
                case ScriptCall { Callee: ScriptMember { Name: "slot" } inner } chained:
                {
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

        private void Bind(SlotBuild slot, string? id, ElementKind kind, SlotBuild? asSlot, ScriptPosition position)
        {
            if (id is null)
                return;
            if (_bindings.ContainsKey(id))
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.DeclaredTwice(id));
                return;
            }
            slot.Owner.Elements[id] = kind;
            _bindings[id] = (slot.Owner, asSlot, kind);
        }

        private void AddToSlot(SlotBuild slot, string method, ScriptCall call, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            if (!CheckId(id, position))
                return;
            switch (method)
            {
                case "slot":
                    AddSlot(slot, call, id, comments, position);
                    return;
                case "add":
                    AddComponent(slot, call, id, comments, position);
                    return;
                case "space":
                    AddSpace(slot, call, id, comments, position);
                    return;
                case "variable":
                    AddVariable(slot, call, id, comments, position);
                    return;
                case "external":
                    AddExternal(slot, call, id, comments, position);
                    return;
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

        private void AddComponent(SlotBuild slot, ScriptCall call, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            var arguments = call.Arguments;
            if (arguments.Count is < 1 or > 2 || TypeOfValue(arguments[0]) is not { } type)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.AddUsage);
                return;
            }
            ScriptObject? members = null;
            if (arguments.Count == 2)
            {
                members = arguments[1] as ScriptObject;
                if (members is null)
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, arguments[1].Position, Words.MembersUsage);
                    return;
                }
            }
            slot.Entries.Add(new ComponentEntry(type, id, members, position, comments));
            Bind(slot, id, ElementKind.Component, null, position);
        }

        private void AddSpace(SlotBuild slot, ScriptCall call, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            var arguments = call.Arguments;
            if (arguments.Count != 1 || arguments[0] is not ScriptString spaceName)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.SpaceUsage);
                return;
            }
            slot.Entries.Add(new SpaceEntry(spaceName.Value, id, position, comments));
            Bind(slot, id, ElementKind.Space, null, position);
        }

        private void AddVariable(SlotBuild slot, ScriptCall call, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            var arguments = call.Arguments;
            if (call.TypeArguments.Count != 1 || arguments.Count is < 1 or > 2 || arguments[0] is not ScriptString path)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.VariableUsage);
                return;
            }
            var variableType = TypeText(call.TypeArguments[0]);
            if (variableType is null)
                return;
            slot.Entries.Add(new VariableEntry(path.Value, variableType, arguments.Count == 2 ? arguments[1] : null, id, position, comments));
            Bind(slot, id, ElementKind.Variable, null, position);
        }

        private void AddExternal(SlotBuild slot, ScriptCall call, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            var arguments = call.Arguments;
            if (id is null || arguments.Count is < 2 or > 4 || TypeOfValue(arguments[0]) is not { } externalType || arguments[1] is not ScriptString externalPath)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, Words.ExternalUsage);
                return;
            }
            if (slot != slot.Owner.Root)
            {
                Refuse(RefusalCodes.UnknownReceiver, position, "an external belongs to the object itself, not one of its slots");
                return;
            }
            ScriptObject? where = null;
            ScriptExpression? index = null;
            if (arguments.Count >= 3)
            {
                if (arguments[2] is ScriptObject whereObject)
                    where = whereObject;
                else if (arguments[2] is not ScriptKeywordLiteral { Word: "null" or "undefined" })
                    index = arguments[2];
            }
            if (arguments.Count == 4)
                index = arguments[3];
            slot.Entries.Add(new ExternalEntry(id, externalType, externalPath.Value, where, index, position, comments));
            Bind(slot, id, ElementKind.External, null, position);
        }

        private SlotBuild? AddSlot(SlotBuild parent, ScriptCall call, string? id, IReadOnlyList<string> comments, ScriptPosition position)
        {
            if (call.Arguments.Count is < 1 or > 2 || call.Arguments[0] is not ScriptString name)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, position, "slot takes a name string and an optional object of slot properties: x.slot(\"Panel\", { Position: ... })");
                return null;
            }
            var child = new SlotBuild(parent.Owner, name.Value, id);
            if (call.Arguments.Count == 2)
                AddProperties(child, call.Arguments[1]);
            parent.Entries.Add(new ChildEntry(child, position, comments));
            Bind(parent, id, ElementKind.Slot, child, position);
            return child;
        }

        private GraphEntry? ReadGraphCall(ScriptCall call, string? id, IReadOnlyList<string> comments)
        {
            if (!CheckId(id, call.Position))
                return null;
            if (call.Arguments.Count != 2 || call.Arguments[0] is not ScriptString name || call.Arguments[1] is not ScriptFunctionExpression body)
            {
                Refuse(RefusalCodes.UnsupportedSyntax, call.Position, Words.GraphUsage);
                return null;
            }
            if (!IsBodyFunction(body, "a graph body"))
                return null;
            return new GraphEntry(name.Value, id, body, call.Position, comments);
        }

        // A body runs once at build time, so it is no closure unless it takes parameters.
        private bool IsBodyFunction(ScriptFunctionExpression function, string what)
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
                Refuse(RefusalCodes.UnsupportedSyntax, function.Position, Words.BodyIsBlock(what));
                return false;
            }
            return true;
        }

        private string? TypeOfValue(ScriptExpression expression)
        {
            switch (expression)
            {
                case ScriptIdentifier or ScriptMember:
                    return DottedName(expression);
                case ScriptInstantiation instantiation when DottedName(instantiation.Target) is { } name:
                    return Generic(name, instantiation.TypeArguments);
                default:
                    return null;
            }
        }

        private static string? DottedName(ScriptExpression expression) => expression switch
        {
            ScriptIdentifier identifier => identifier.Name,
            ScriptMember { Optional: false } member when DottedName(member.Target) is { } outer => outer + "." + member.Name,
            _ => null,
        };

        // Every argument is read even after one is refused, so all refusals are reported.
        private string? Generic(string name, IReadOnlyList<ScriptType> types)
        {
            var arguments = types.Select(TypeText).ToList();
            return arguments.Any(argument => argument is null) ? null : $"{name}<{string.Join(", ", arguments)}>";
        }

        private string? TypeText(ScriptType type)
        {
            switch (type)
            {
                case ScriptNamedType named:
                {
                    if (named.Name.Contains('.', StringComparison.Ordinal))
                    {
                        Refuse(RefusalCodes.UnsupportedSyntax, named.Position, $"the qualified type {named.Name}: write the type's own name");
                        return null;
                    }
                    return named.Arguments.Count == 0 ? named.Name : Generic(named.Name, named.Arguments);
                }
                case ScriptUnionType union:
                {
                    var options = union.Options.Where(option => option is not ScriptNamedType { Name: "null" or "undefined" }).ToList();
                    if (options.Count == 1 && union.Options.Count == 2)
                    {
                        var inner = TypeText(options[0]);
                        return inner is null ? null : inner + "?";
                    }
                    Refuse(RefusalCodes.UnsupportedSyntax, union.Position, "a union type: only T | null is written, as T?");
                    return null;
                }
                case ScriptArrayType array:
                    Refuse(RefusalCodes.UnsupportedSyntax, array.Position, "an array type: name the engine's collection type");
                    return null;
                case ScriptObjectType objectType:
                    Refuse(RefusalCodes.UnsupportedSyntax, objectType.Position, "an object type: only a module's return type lists members");
                    return null;
                case ScriptUnsupportedType unsupported:
                    Refuse(unsupported.Construct == "function type" ? RefusalCodes.Closure : RefusalCodes.UnsupportedSyntax, unsupported.Position,
                        $"a {unsupported.Construct} is not in the subset");
                    return null;
                default:
                    return null;
            }
        }
    }
}
