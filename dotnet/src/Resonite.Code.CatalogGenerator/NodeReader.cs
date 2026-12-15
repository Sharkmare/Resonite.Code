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

    /// <summary>The references that are GlobalRef&lt;T&gt;: the binding holds them as SyncRef&lt;IGlobalValueProxy&lt;T&gt;&gt;, filled by a companion component.</summary>
    public List<string> Globals { get; } = [];

    public RunnerPort? Fires { get; set; }
    public bool IsVariable { get; set; }

    /// <summary>NodeOverloadAttribute: the group the editor's overload search picks this node from.</summary>
    public string? Overload { get; set; }

    /// <summary>The Coder&lt;T&gt; property IsValidGenericType reads (SupportsAddSub, IsEnginePrimitive), or Unreadable when it reads more.</summary>
    public string? ValidWhen { get; set; }

    /// <summary>Per type parameter: unmanaged, struct or class, as OverloadSearchContext.CanAccomodate tests them.</summary>
    public List<(int Position, string Constraint)> Constraints { get; } = [];
}

/// <summary>Reads a node's ports from its runtime type the way NodeMetadataHelper.GetMetadata does.</summary>
internal static class NodeReader
{
    private const string Core = "ProtoFlux.Core.";
    private const string OwnPort = "*";

    /// <summary>The two engine bases that make a node fire by itself, and the port each binds its runner through.</summary>
    private static readonly Dictionary<string, RunnerPort> RunnerBases = new(StringComparer.Ordinal)
    {
        ["ProtoFlux.Runtimes.Execution.Nodes.Actions.FireOnChange`2"] = new("change", "OnlyForUser"),
        ["ProtoFlux.Runtimes.Execution.Nodes.Actions.UserUpdateBase"] = new("update", "UpdatingUser"),
    };

    public const string Unreadable = "unreadable";

    public static GeneratedNode Read(Type nodeType, IlReader il)
    {
        var node = new GeneratedNode();
        ReadOverload(nodeType, il, node);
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
                    case Core + "Reference`1":
                        node.References.Add((field.Name, argument));
                        break;
                    case Core + "GlobalRef`1":
                        node.References.Add((field.Name, argument));
                        node.Globals.Add(field.Name);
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

    /// <summary>Per type parameter: unmanaged, struct or class, as OverloadSearchContext.CanAccomodate tests them.</summary>
    public static IEnumerable<(int Position, string Constraint)> Constraints(Type definition)
    {
        foreach (var parameter in definition.GetGenericArguments())
        {
            var attributes = parameter.GenericParameterAttributes;
            var unmanaged = parameter.GetCustomAttributesData().Any(attribute => attribute.AttributeType.Name == "IsUnmanagedAttribute");
            var constraint = unmanaged ? "unmanaged"
                : attributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint) ? "struct"
                : attributes.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint) ? "class"
                : null;
            if (constraint is not null)
                yield return (parameter.GenericParameterPosition, constraint);
        }
    }

    private static void ReadOverload(Type nodeType, IlReader il, GeneratedNode node)
    {
        var definition = nodeType.IsGenericType ? nodeType.GetGenericTypeDefinition() : nodeType;
        node.Overload = definition.GetCustomAttributesData()
            .FirstOrDefault(attribute => attribute.AttributeType.FullName == Core + "NodeOverloadAttribute")?
            .ConstructorArguments.FirstOrDefault().Value as string;
        if (!definition.IsGenericTypeDefinition)
            return;

        node.Constraints.AddRange(Constraints(definition));
        node.ValidWhen = ValidWhen(definition, il);
    }

    /// <summary>The Coder&lt;T&gt; property a generic type's IsValidGenericType reads, null without one, Unreadable when it reads more.</summary>
    public static string? ValidWhen(Type definition, IlReader il)
    {
        // ReflectionExtensions.IsValidGenericType and OverloadSearchContext read this property; most answer with one Coder<T> property
        var property = definition.GetProperty("IsValidGenericType", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
        if (property?.GetMethod is not { } getter)
            return null;
        var calls = (il.Read(getter) ?? []).Where(instruction => instruction.Code.FlowControl == System.Reflection.Emit.FlowControl.Call).ToList();
        return calls.Count == 1 && calls[0].Name is { } call && (call.StartsWith("get_Supports", StringComparison.Ordinal) || call == "get_" + EnginePrimitive)
            ? call["get_".Length..]
            : Unreadable;
    }

    /// <summary>Coder&lt;T&gt;.IsEnginePrimitive: T has an encoder, decoder, saver and loader, so a Sync&lt;T&gt; can hold it.</summary>
    public const string EnginePrimitive = "IsEnginePrimitive";

    /// <summary>ReflectionHelper.EnumerateAllInstanceFields with the public instance flags GetMetadata passes.</summary>
    private static IEnumerable<FieldInfo> AllInstanceFields(Type type)
    {
        var chain = new List<Type>();
        for (var current = type; current is not null && current.FullName != "System.Object"; current = current.BaseType)
            chain.Insert(0, current);
        return chain.SelectMany(link => link.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly));
    }

    private static bool Implements(Type type, string interfaceName) =>
        type.FullName == interfaceName || type.GetInterfaces().Any(face => face.FullName == interfaceName);

    /// <summary>ValueInputList&lt;T&gt;, ObjectOutputList&lt;T&gt; and the like carry their element type as their argument.</summary>
    private static Type ListElement(Type listType) =>
        listType.IsGenericType ? listType.GetGenericArguments()[0] : listType;
}
