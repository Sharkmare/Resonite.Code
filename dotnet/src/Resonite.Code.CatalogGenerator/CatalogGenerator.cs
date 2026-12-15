using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Resonite.Code.CatalogGenerator;

/// <summary>What the generator could not place, so a reader can see what the catalog leaves out.</summary>
public sealed class GenerationReport
{
    public int ComponentCount { get; set; }
    public int NodeCount { get; set; }
    public int TypeCount { get; set; }
    public List<string> Collisions { get; } = [];
    public List<string> TypeCollisions { get; } = [];
    public List<string> UnclassifiedMembers { get; } = [];
    public List<string> UnencodedTypes { get; } = [];
    public List<string> UnreadVersions { get; } = [];
    public List<string> NodesWithoutRuntimeType { get; } = [];
    public List<string> UnreadValidity { get; } = [];
    public bool CoderUnread { get; set; }

    public IEnumerable<string> Lines()
    {
        yield return $"{ComponentCount} components, {NodeCount} nodes, {TypeCount} types";
        foreach (var (title, items) in new[]
        {
            ("names taken by an earlier type (the later one is left out)", Collisions),
            ("type names two types share (the later one is left out)", TypeCollisions),
            ("members of no known sync element kind (written as struct)", UnclassifiedMembers),
            ("types the engine does not encode (written with an empty encoded name)", UnencodedTypes),
            ("components whose Version is not a constant (written as 0)", UnreadVersions),
            ("node bindings with no runtime node type (left out)", NodesWithoutRuntimeType),
            ("generic types whose IsValidGenericType is not one Coder<T> property of their one parameter (written without validTypes or validWhen)", UnreadValidity),
        })
        {
            yield return $"{items.Count} {title}";
            foreach (var item in items)
                yield return "  " + item;
        }

        if (CoderUnread)
            yield return "Elements.Core Coder<T> was not read: no node has validTypes";
    }
}

public static class CatalogGenerator
{
    public const string Format = "resonite-code-catalog";
    public const int FormatVersion = 1;
    private const string ComponentType = "FrooxEngine.Component";
    private const string ComponentBaseDefinition = "FrooxEngine.ComponentBase`1";
    private const string NodeBindingType = "FrooxEngine.ProtoFlux.ProtoFluxNode";
    private const string BindingNamespacePrefix = "FrooxEngine.";

    public static (JsonObject Catalog, GenerationReport Report) Generate(EngineInstall install)
    {
        var names = new EngineTypeNames(install.DataModelAssemblies);
        var reader = new ComponentReader(names);
        var report = new GenerationReport();
        using var il = new IlReader();
        var coder = CoderCapabilities.Read(install, il);
        var attaches = new AttachReader(il, install.ResolveType);
        report.CoderUnread = coder is null;
        var usedTypes = new UsedTypes();
        var writer = new MemberWriter(names, reader, usedTypes);
        var component = install.RequireType(ComponentType);
        var nodeBinding = install.RequireType(NodeBindingType);

        var baseMembers = reader.Members(install.RequireType(ComponentBaseDefinition).MakeGenericType(component));
        var baseNames = baseMembers.Select(member => member.Name).ToHashSet(StringComparer.Ordinal);
        var shared = SharedWithComponent(component, names);
        var bindingNames = reader.Members(nodeBinding).Select(member => member.Name).ToHashSet(StringComparer.Ordinal);

        var components = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var nodes = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var type in install.DataModelAssemblies.SelectMany(LoadableTypes).OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (!type.IsClass || type.IsAbstract || !DerivesFrom(type, component))
                continue;
            var key = names.Text(type);
            if (DerivesFrom(type, nodeBinding))
            {
                if (RuntimeNode(type, install) is not { } runtimeType)
                {
                    report.NodesWithoutRuntimeType.Add(type.FullName!);
                    continue;
                }

                AddUnique(nodes, key, type, () => NodeEntry(type, NodeReader.Read(runtimeType, il), reader, bindingNames, names, usedTypes, writer, coder, report), report);
                continue;
            }

            AddUnique(components, key, type, () => ComponentEntry(type, reader, baseNames, shared, names, usedTypes, writer, il, attaches, coder, report), report);
        }

        var baseEntry = new JsonObject();
        foreach (var member in baseMembers)
            baseEntry[member.Name] = writer.Entry(member);
        var syncObjects = writer.SyncObjectEntries();

        var types = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (key, type) in usedTypes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            types[key] = TypeEntry(type, names, report);

        report.TypeCollisions.AddRange(usedTypes.Collisions);
        report.UnclassifiedMembers.AddRange(reader.Unclassified);
        report.ComponentCount = components.Count;
        report.NodeCount = nodes.Count;
        report.TypeCount = types.Count;
        var catalog = new JsonObject
        {
            ["format"] = Format,
            ["formatVersion"] = FormatVersion,
            ["engineVersion"] = install.EngineVersion,
            ["note"] = "Generated by resonite-code catalog from the engine assemblies of this version.",
            ["types"] = ToObject(types),
            ["componentBase"] = new JsonObject { ["members"] = baseEntry },
            ["components"] = ToObject(components),
            ["nodes"] = ToObject(nodes),
            ["syncObjects"] = ToObject(syncObjects),
        };
        return (catalog, report);
    }

    public static string Serialize(JsonObject catalog) =>
        catalog.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";

    private static JsonObject ComponentEntry(Type type, ComponentReader reader, HashSet<string> baseNames, HashSet<string> shared,
        EngineTypeNames names, UsedTypes usedTypes, MemberWriter writer, IlReader il, AttachReader attaches, CoderCapabilities? coder, GenerationReport report)
    {
        var entry = new JsonObject { ["encoded"] = names.Encoded(type, withArguments: false) ?? "" };
        AddTypeParameters(entry, type, inherited: type.DeclaringType is { IsGenericType: true });
        if (type.IsGenericTypeDefinition)
        {
            var constraints = NodeReader.Constraints(type).ToList();
            AddConstraints(entry, type.GetGenericArguments(), constraints);
            AddValidity(entry, type, type.GetGenericArguments(), NodeReader.ValidWhen(type, il), constraints, coder, report);
        }
        var version = ComponentReader.Version(type);
        if (version is null)
            report.UnreadVersions.Add(names.Text(type));
        if (version > 0)
            entry["version"] = version;
        var implements = Implemented(type, shared, names);
        if (implements.Count > 0)
            entry["implements"] = new JsonArray(implements.Select(name => (JsonNode)name).ToArray());
        var members = new JsonObject();
        foreach (var member in reader.Members(type))
            if (!baseNames.Contains(member.Name))
                members[member.Name] = writer.Entry(member);
        entry["members"] = members;
        entry["complete"] = true;
        if (writer.Methods(type) is { Count: > 0 } methods)
            entry["methods"] = methods;
        var added = attaches.Read(type);
        if (added.Count > 0)
            entry["attaches"] = new JsonArray(added
                .Select(attached => (JsonNode)new JsonObject { ["component"] = names.Text(attached.Component), ["when"] = attached.When })
                .ToArray());
        return entry;
    }

    /// <summary>The runtime node a binding wraps: its own NodeType, else the nearest base's (ValueInput&lt;T&gt;, CallInput have none of their own).</summary>
    private static Type? RuntimeNode(Type binding, EngineInstall install)
    {
        for (var current = binding; current is not null; current = current.BaseType)
        {
            var definition = current.IsGenericType ? current.GetGenericTypeDefinition() : current;
            var fullName = definition.FullName!;
            if (!fullName.StartsWith(BindingNamespacePrefix, StringComparison.Ordinal))
                return null;
            if (install.FindType(fullName[BindingNamespacePrefix.Length..]) is not { } runtime)
                continue;
            return current == binding || !runtime.IsGenericTypeDefinition ? runtime : runtime.MakeGenericType(current.GetGenericArguments());
        }

        return null;
    }

    private static JsonObject NodeEntry(Type binding, GeneratedNode node, ComponentReader reader, HashSet<string> bindingNames,
        EngineTypeNames names, UsedTypes usedTypes, MemberWriter writer, CoderCapabilities? coder, GenerationReport report)
    {
        var entry = new JsonObject { ["encoded"] = names.Encoded(binding, withArguments: false) ?? "" };
        AddTypeParameters(entry, binding);
        AddOverload(entry, binding, node, coder, report);
        AddPorts(entry, "inputs", node.Inputs, names, usedTypes);
        AddPorts(entry, "references", node.References, names, usedTypes);
        AddNames(entry, "globals", node.Globals);
        AddPorts(entry, "outputs", node.Outputs, names, usedTypes);
        AddNames(entry, "operations", node.Operations);
        AddNames(entry, "impulseOutputs", node.ImpulseOutputs);
        if (node.Fires is { } fires)
            entry["fires"] = new JsonObject { ["by"] = fires.By, ["runner"] = fires.Port };
        if (node.IsVariable)
            entry["variable"] = true;
        AddPorts(entry, "inputLists", node.InputLists, names, usedTypes);
        AddPorts(entry, "outputLists", node.OutputLists, names, usedTypes);
        AddNames(entry, "impulseLists", node.ImpulseLists);
        AddNames(entry, "operationLists", node.OperationLists);
        AddNames(entry, "referenceLists", node.ReferenceLists);

        var ports = node.Inputs.Concat(node.References).Concat(node.Outputs).Concat(node.InputLists).Concat(node.OutputLists).Select(port => port.Name)
            .Concat(node.Operations).Concat(node.ImpulseOutputs).Concat(node.ImpulseLists).Concat(node.OperationLists).Concat(node.ReferenceLists)
            .Concat(bindingNames)
            .ToHashSet(StringComparer.Ordinal);
        var members = new JsonObject();
        foreach (var member in reader.Members(binding, ports))
            members[member.Name] = writer.Entry(member);
        if (members.Count > 0)
            entry["members"] = members;
        return entry;
    }

    private static void AddConstraints(JsonObject entry, Type[] parameters, IEnumerable<(int Position, string Constraint)> found)
    {
        var constraints = new JsonObject();
        foreach (var (position, constraint) in found.Where(pair => pair.Position < parameters.Length))
            constraints[parameters[position].Name] = constraint;
        if (constraints.Count > 0)
            entry["typeConstraints"] = constraints;
    }

    private static void AddOverload(JsonObject entry, Type binding, GeneratedNode node, CoderCapabilities? coder, GenerationReport report)
    {
        if (node.Overload is { } overload)
            entry["overload"] = overload;
        var parameters = binding.IsGenericTypeDefinition ? binding.GetGenericArguments() : [];
        AddConstraints(entry, parameters, node.Constraints);
        AddValidity(entry, binding, parameters, node.ValidWhen, node.Constraints, coder, report);
    }

    /// <summary>validTypes for a Coder&lt;T&gt; capability, validWhen for IsEnginePrimitive, whose types are open (every enum, every nullable).</summary>
    private static void AddValidity(JsonObject entry, Type type, Type[] parameters, string? validWhen, IReadOnlyList<(int Position, string Constraint)> constraints,
        CoderCapabilities? coder, GenerationReport report)
    {
        if (validWhen is null || parameters.Length == 0)
            return;
        if (validWhen == NodeReader.EnginePrimitive && parameters.Length == 1)
        {
            entry["validWhen"] = validWhen;
            return;
        }

        var valid = validWhen == NodeReader.Unreadable || validWhen == NodeReader.EnginePrimitive ? null : coder?.TypesWith(validWhen);
        if (valid is null)
        {
            report.UnreadValidity.Add($"{type.FullName}: {validWhen}");
            return;
        }

        // Coder<string> exists, but string is no type argument for an unmanaged parameter.
        var unmanaged = constraints.Any(pair => pair.Position == 0 && pair.Constraint is "unmanaged" or "struct");
        entry["validTypes"] = new JsonArray(valid.Where(text => !unmanaged || text != "string").Select(text => (JsonNode)text).ToArray());
    }

    private static JsonObject TypeEntry(Type type, EngineTypeNames names, GenerationReport report)
    {
        var encoded = names.Encoded(type, withArguments: !type.IsGenericTypeDefinition);
        if (encoded is null)
            report.UnencodedTypes.Add(type.FullName ?? type.Name);
        var entry = new JsonObject
        {
            ["kind"] = type.IsEnum ? "enum" : type.IsValueType || names.IsEnginePrimitive(type) ? "value" : "reference",
            ["encoded"] = encoded ?? "",
        };
        AddTypeParameters(entry, type);
        if (!type.IsEnum)
            return entry;

        var values = type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (field.Name, Value: Convert.ToDecimal(field.GetRawConstantValue())))
            .OrderBy(pair => pair.Value)
            .Select(pair => (JsonNode)pair.Name);
        entry["values"] = new JsonArray(values.ToArray());
        if (type.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == "System.FlagsAttribute"))
            entry["flags"] = true;
        return entry;
    }

    /// <summary>Records every type a name uses, a generic one also by its definition, which companions and member types are encoded from.</summary>
    internal static string Use(Type type, EngineTypeNames names, UsedTypes usedTypes)
    {
        Collect(type, names, usedTypes);
        return names.Text(type);
    }

    private static void Collect(Type type, EngineTypeNames names, UsedTypes usedTypes)
    {
        if (type.IsGenericParameter)
            return;
        if (type.IsArray || type.IsByRef)
        {
            Collect(type.GetElementType()!, names, usedTypes);
            return;
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
                Collect(argument, names, usedTypes);
            if (!EngineTypeNames.IsNullable(type))
            {
                var definition = type.GetGenericTypeDefinition();
                usedTypes.TryAdd(names.Text(definition), definition);
            }

            return;
        }

        usedTypes.TryAdd(names.Text(type), type);
    }

    private static void AddPorts(JsonObject entry, string key, List<(string Name, Type Type)> ports, EngineTypeNames names, UsedTypes usedTypes)
    {
        if (ports.Count == 0)
            return;
        var section = new JsonObject();
        foreach (var (name, type) in ports)
            section[name] = Use(type, names, usedTypes);
        entry[key] = section;
    }

    private static void AddNames(JsonObject entry, string key, List<string> items)
    {
        if (items.Count > 0)
            entry[key] = new JsonArray(items.Select(item => (JsonNode)item).ToArray());
    }

    private static void AddTypeParameters(JsonObject entry, Type type, bool inherited = false)
    {
        if (!type.IsGenericTypeDefinition)
            return;
        var parameters = inherited ? type.GetGenericArguments() : EngineTypeNames.OwnGenericArguments(type);
        entry["typeParameters"] = new JsonArray(parameters.Select(parameter => (JsonNode)parameter.Name).ToArray());
    }

    /// <summary>The interfaces and base types a reference may ask for, without those every component has.</summary>
    private static List<string> Implemented(Type type, HashSet<string> shared, EngineTypeNames names)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var face in type.GetInterfaces())
            found.Add(names.Text(face));
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            found.Add(names.Text(current));
        found.ExceptWith(shared);
        found.RemoveWhere(name => name.StartsWith("ComponentBase<", StringComparison.Ordinal));
        return found.ToList();
    }

    private static HashSet<string> SharedWithComponent(Type component, EngineTypeNames names)
    {
        var shared = component.GetInterfaces().Select(names.Text).ToHashSet(StringComparer.Ordinal);
        for (var current = component; current is not null; current = current.BaseType)
            shared.Add(names.Text(current));
        return shared;
    }

    private static void AddUnique(SortedDictionary<string, JsonObject> section, string key, Type type, Func<JsonObject> build, GenerationReport report)
    {
        if (section.ContainsKey(key))
        {
            report.Collisions.Add($"{key}: {type.FullName}");
            return;
        }

        section[key] = build();
    }

    private static bool DerivesFrom(Type type, Type ancestor)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (current == ancestor)
                return true;
        return false;
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(type => type is not null)!;
        }
    }

    private static JsonObject ToObject(SortedDictionary<string, JsonObject> entries)
    {
        var result = new JsonObject();
        foreach (var (key, value) in entries)
            result[key] = value;
        return result;
    }
}

/// <summary>The types the catalog's names use, keyed by name, with every name two types would share.</summary>
internal sealed class UsedTypes : Dictionary<string, Type>
{
    public UsedTypes() : base(StringComparer.Ordinal) { }

    public SortedSet<string> Collisions { get; } = new(StringComparer.Ordinal);

    public new bool TryAdd(string key, Type type)
    {
        if (base.TryAdd(key, type))
            return true;
        if (this[key] != type)
            Collisions.Add($"{key}: {this[key].FullName} and {type.FullName}");
        return false;
    }
}
