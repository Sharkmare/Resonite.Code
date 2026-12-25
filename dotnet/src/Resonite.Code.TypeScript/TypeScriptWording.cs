using Resonite.Code.Scripting;

namespace Resonite.Code.TypeScript;

internal static class TypeScriptWording
{
    public static readonly ScriptWording Instance = new()
    {
        ObjectUsage = "object takes a name string and an optional object of slot properties: object(\"Door\", { Position: ... })",
        PropertiesUsage = "slot properties are an object literal: { Position: float3(0, 1, 0) }",
        DeclaredTwice = (id) => $"the const {id} is declared twice",
        AddUsage = "add takes a component type and an optional object of members: x.add(BoxMesh, { Size: float3(1, 1, 1) })",
        MembersUsage = "a component's members are an object literal",
        SpaceUsage = "space takes its name as a string: x.space(\"Door\")",
        VariableUsage = "variable takes its type and path, and an optional value: x.variable<bool>(\"Door/IsOpen\", false)",
        ExternalUsage = "an external is a const: const font = x.external(FontChain, \"Root/Assets\", { where }, index)",
        GraphUsage = "graph takes a name string and its body: graph(\"Logic\", () => { ... })",
        BodyIsBlock = (what) => $"{what} is a block: () => {{ ... }}",
        FileHolds = "a file holds objects, graphs and modules: object(...), graph(...), x.slot(...), x.add(...) and function declarations",
        UnboundedLoop = (construct) => $"{construct}: ProtoFlux has no loop without a count; a counted for (let i = 0; i < n; i++) becomes a For node",
        ReturnTypeUsage = "a module's return type lists its outputs: { snapped: float; Done: impulse }",
        InputNeedsType = (name) => $"the module input {name} needs a type: {name}: float",
        OptionalInput = (name) => $"an optional input is written with its default: {name}: T = value, or = unwired",
        ReturnUsage = "a module returns an object of its data outputs: return { snapped: value }",
        GraphBodyHolds = "a graph body holds runs(...), input<T>(), const and let nodes, when(...) and drive(...)",
        InputUsage = "input takes its type and an optional default: input<User>()",
        WhenUsage = "when takes an impulse output and a block: when(ButtonEvents({ Button: press }).Pressed, () => { ... })",
        DriveUsage = "drive takes the field and its value: drive(panel.Position, value)",
        DriveTarget = "drive's first argument is a field of the object: panel.Position",
        StepName = "a name inside a when block names the node it fires: const wait = StartAsyncTask(...)",
        NamedStep = "a named step is a node call: const wait = StartAsyncTask()",
        FireUsage = "fire takes a named node and an optional operation: fire(wait), fire(wait, \"Run\")",
        ViaUsage = "via takes a node call, the operation's name and optional output blocks: via(If({ Condition: c }), \"Run\")",
        OutputBlocksUsage = "a node's output blocks are an object: { Next: () => { ... } }",
        OutputBlockUsage = (name) => $"the output block {name} is () => {{ ... }}",
        ForUsage = "for: only the counted form for (let i = 0; i < count; i++) has a For node; ProtoFlux has no loop without a count",
        ConstWrite = (name) => $"{name} is a const: a store that steps write is declared with let",
        WriteTargetUsage = "a write goes into $[\"Path\"], a let store or a field of the object",
        GraphOutsideInput = (name, owner) => $"{name} is an id of the object \"{owner}\", which a graph outside it cannot reach; take it as an input<T>()",
        VariableByPath = "$ reads a dynamic variable by its path: $[\"Space/Name\"]",
        TypeOfUsage = "typeof names a type: typeof float3, typeof ValueField<int>",
        FunctionValue = "a function value: ProtoFlux has no value that is a function; only the body of graph(...), when(...) or an output block is () => { ... }",
        ComputedPath = "a dynamic variable path computed at run time: the path is fixed when the graph is built; write it as a string, $[\"Space/Name\"]",
        MapEntry = "a Map entry is [key, value]",
        NewUsage = "new: a component is added with x.add(Type, { ... }), a dictionary is new Map([[key, value]])",
        MethodCall = "a method call: a node is called by its type, T({ Input: value })",
    };
}
