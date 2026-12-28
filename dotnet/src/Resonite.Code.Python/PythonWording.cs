using Resonite.Code.Scripting;

namespace Resonite.Code.Python;

internal static class PythonWording
{
    public static readonly ScriptWording Instance = new()
    {
        ObjectUsage = "object takes a name string and optional slot properties: object(\"Door\", Position=...)",
        PropertiesUsage = "slot properties are named arguments: Position=float3(0, 1, 0)",
        DeclaredTwice = (id) => $"the name {id} is bound twice",
        AddUsage = "add takes a component type and its members as named arguments: x.add(BoxMesh, Size=float3(1, 1, 1))",
        MembersUsage = "a component\'s members are named arguments",
        SlotUsage = "slot takes a name string and optional slot properties: x.slot(\"Panel\", Position=...)",
        SpaceUsage = "space takes its name as a string: x.space(\"Door\")",
        VariableUsage = "variable takes its type and path, and an optional value: x.variable[bool](\"Door/IsOpen\", False)",
        ExternalUsage = "an external is bound to a name: font = x.external(FontChain, \"Root/Assets\", where=..., index=0)",
        GraphUsage = "a graph is a with block: with x.graph(\"Logic\"):",
        BodyIsBlock = (what) => $"{what} is an indented block",
        FileHolds = "a file holds objects, graphs and modules: object(...), x.slot(...), x.add(...), with x.graph(...): and def",
        UnboundedLoop = (construct) => $"{construct}: ProtoFlux has no loop without a count; for i in range(n) becomes a For node",
        ReturnTypeUsage = "a module\'s return annotation lists its outputs: -> {\"snapped\": float, \"Done\": impulse}",
        InputNeedsType = (name) => $"the module input {name} needs a type: {name}: float",
        OptionalInput = (name) => $"an optional input is written with its default: {name}: T = value, or = unwired",
        ReturnUsage = "a module returns its data outputs: return {\"snapped\": value}",
        GraphBodyHolds = "a graph holds runs(...), input[T](), named nodes, with when(...): and drive(...)",
        InputUsage = "input takes its type and an optional default: input[User]()",
        WhenUsage = "when takes an impulse output and a block: with when(ButtonEvents(Button=press).Pressed):",
        DriveUsage = "drive takes the field and its value: drive(panel.Position, value)",
        DriveTarget = "drive\'s first argument is a field of the object: panel.Position",
        StepName = "a name inside a when block names the node it fires: wait = StartAsyncTask()",
        NamedStep = "a named step is a node call: wait = StartAsyncTask()",
        FireUsage = "fire takes a named node and an optional operation: fire(wait), fire(wait, \"Run\")",
        ViaUsage = "via takes a node call and the operation\'s name: via(If(Condition=c), \"Run\")",
        OutputBlocksUsage = "a node\'s output blocks are written under it: with If(Condition=c) as node: with node.OnTrue:",
        OutputBlockUsage = (name) => $"the output {name} is followed by its indented block",
        ForUsage = "for: only for i in range(n) has a For node; ProtoFlux has no loop without a count",
        ConstWrite = (name) => $"{name} is bound once and is not a store: a later write takes a variable ($ is var[\"Path\"]), a field, or a name bound to StoredValue or LocalValue",
        WriteTargetUsage = "a write goes into var[\"Path\"], a store or a field of the object",
        GraphOutsideInput = (name, owner) => $"{name} is an id of the object \"{owner}\", which a graph outside it cannot reach; take it as an input[T]()",
        VariableByPath = "var reads a dynamic variable by its path: var[\"Space/Name\"]",
        TypeOfUsage = "typeof names a type: typeof(float3), typeof(ValueField[int])",
        FunctionValue = "a function value: ProtoFlux has no value that is a function",
        ComputedPath = "a dynamic variable path computed at run time: the path is fixed when the graph is built; write it as a string, var[\"Space/Name\"]",
        MapEntry = "a dictionary entry is key: value",
        NewUsage = "a component is added with x.add(Type, ...), a dictionary is {key: value}",
        MethodCall = "a method call: a node is called by its type, T(Input=value)",
    };
}
