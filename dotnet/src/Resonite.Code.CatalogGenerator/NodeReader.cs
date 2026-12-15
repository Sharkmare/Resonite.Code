using System.Reflection;

namespace Resonite.Code.CatalogGenerator;

internal sealed record RunnerPort(string By, string Port);

internal sealed class GeneratedNode
{
    public List<(string Name, Type Type)> Inputs { get; } = [];
    public List<(string Name, Type Type)> References { get; } = [];
    public List<(string Name, Type Type)> Outputs { get; } = [];
    public List<string> Operations { get; } = [];
    public List<string> ImpulseOutputs { get; } = [];
    public List<(string Name, Type Type)> InputLists { get; } = [];
    public List<(string Name, Type Type)> OutputLists { get; } = [];
    public List<string> ImpulseLists { get; } = [];
    public List<string> OperationLists { get; } = [];
    public List<string> ReferenceLists { get; } = [];
    public RunnerPort? Fires { get; set; }
    public bool IsVariable { get; set; }
}

// Reads a ProtoFlux node's ports from its runtime type the way NodeMetadataHelper.GetMetadata does: every
// public instance field from the base type down, classified by its port type, then the node's own output and
// operation from the interfaces it implements.
internal static class NodeReader
{
    private const string Core = "ProtoFlux.Core.";
    private const string OwnPort = "*";

    // The two engine bases that make a node fire by itself, and the port each binds its runner through.
    private static readonly Dictionary<string, RunnerPort> RunnerBases = new(StringComparer.Ordinal)
    {
        ["ProtoFlux.Runtimes.Execution.Nodes.Actions.FireOnChange`2"] = new("change", "OnlyForUser"),
        ["ProtoFlux.Runtimes.Execution.Nodes.Actions.UserUpdateBase"] = new("update", "UpdatingUser"),
    };

    public static GeneratedNode Read(Type nodeType)
    {
        var node = new GeneratedNode();
        foreach (var field in AllInstanceFields(nodeType))
        {
            var fieldType = field.FieldType;
            if (Implements(fieldType, Core + "IInputList"))
                node.InputLists.Add((field.Name, ListElement(fieldType)));
            else if (Implements(fieldType, Core + "IOutputList"))
                node.OutputLists.Add((field.Name, ListElement(fieldType)));
            else if (fieldType.IsGenericType)
            {
                var argument = fieldType.GetGenericArguments()[0];
                switch (fieldType.GetGenericTypeDefinition().FullName)
                {
                    case Core + "ValueArgument`1" or Core + "ValueInput`1" or Core + "ObjectArgument`1" or Core + "ObjectInput`1":
                        node.Inputs.Add((field.Name, argument));
                        break;
                    case Core + "ValueOutput`1" or Core + "ObjectOutput`1":
                        node.Outputs.Add((field.Name, argument));
                        break;
                    case Core + "Reference`1" or Core + "GlobalRef`1":
                        node.References.Add((field.Name, argument));
                        break;
                }
            }
            else if (Implements(fieldType, Core + "IImpulse"))
                node.ImpulseOutputs.Add(field.Name);
            else if (Implements(fieldType, Core + "IImpulseList"))
                node.ImpulseLists.Add(field.Name);
            else if (fieldType.FullName is Core + "Operation" or Core + "AsyncOperation")
                node.Operations.Add(field.Name);
            else if (fieldType.FullName is Core + "SyncOperationList" or Core + "AsyncOperationList" or Core + "MixedOperationList")
                node.OperationLists.Add(field.Name);
            else if (fieldType.FullName == Core + "GlobalRefList")
                node.ReferenceLists.Add(field.Name);
        }

        foreach (var face in nodeType.GetInterfaces())
        {
            if (face.IsGenericType && face.GetGenericTypeDefinition().FullName == Core + "IOutput`1")
                node.Outputs.Add((OwnPort, face.GetGenericArguments()[0]));
            if (face.FullName is Core + "ISyncOperation" or Core + "IAsyncOperation")
                node.Operations.Add(OwnPort);
            if (face.IsGenericType && face.GetGenericTypeDefinition().FullName == "ProtoFlux.Runtimes.Execution.IVariable`2")
                node.IsVariable = true;
        }

        for (var type = nodeType; type is not null; type = type.BaseType)
        {
            var name = type.IsGenericType ? type.GetGenericTypeDefinition().FullName : type.FullName;
            if (name is not null && RunnerBases.TryGetValue(name, out var runner))
            {
                node.Fires = runner;
                break;
            }
        }

        return node;
    }

    // ReflectionHelper.EnumerateAllInstanceFields with the public instance flags GetMetadata passes.
    private static IEnumerable<FieldInfo> AllInstanceFields(Type type)
    {
        var chain = new List<Type>();
        for (var current = type; current is not null && current.FullName != "System.Object"; current = current.BaseType)
            chain.Insert(0, current);
        return chain.SelectMany(link => link.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly));
    }

    private static bool Implements(Type type, string interfaceName) =>
        type.FullName == interfaceName || type.GetInterfaces().Any(face => face.FullName == interfaceName);

    // ValueInputList<T>, ObjectOutputList<T> and the like carry their element type as their argument.
    private static Type ListElement(Type listType) =>
        listType.IsGenericType ? listType.GetGenericArguments()[0] : listType;
}
