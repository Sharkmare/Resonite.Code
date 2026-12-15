using System.Reflection;
using System.Text.Json.Nodes;

namespace Resonite.Code.CatalogGenerator;

// Writes member entries, and collects the sync objects (SyncObject structures) they name, read the way a
// component is read: a sync object is a Worker with members of its own.
internal sealed class MemberWriter(EngineTypeNames names, ComponentReader reader, Dictionary<string, Type> usedTypes)
{
    private const string SyncMethodAttribute = "FrooxEngine.SyncMethod";
    private const BindingFlags InstanceMethods = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly Dictionary<string, Type> _syncObjects = new(StringComparer.Ordinal);

    public JsonObject Entry(GeneratedMember member)
    {
        var entry = new JsonObject { ["kind"] = member.Kind };
        switch (member.Kind)
        {
            case "struct" when member.ValueType is { } syncObject:
                entry["type"] = SyncObjectName(syncObject);
                _syncObjects.TryAdd(SyncObjectName(Definition(syncObject)), Definition(syncObject));
                break;
            case "delegate" or "delegateList" when member.ValueType is { } delegateType:
                entry["type"] = CatalogGenerator.Use(delegateType, names, usedTypes);
                if (Signature(delegateType.GetMethod("Invoke")) is { } signature)
                    entry["signature"] = signature;
                break;
            case "dictionary" or "bag" or "structList" when member.ValueType is { } element:
                if (member.KeyType is { } key)
                    entry["keyType"] = CatalogGenerator.Use(key, names, usedTypes);
                entry["value"] = Entry(reader.Element(element));
                break;
            default:
                if (member.ValueType is { } valueType)
                    entry["type"] = CatalogGenerator.Use(valueType, names, usedTypes);
                break;
        }

        if (member.Target is { } target)
            entry["target"] = CatalogGenerator.Use(target, names, usedTypes);
        if (member.NonPersistent)
            entry["nonPersistent"] = true;
        return entry;
    }

    // Every sync object named so far, and those their members name in turn.
    public SortedDictionary<string, JsonObject> SyncObjectEntries()
    {
        var entries = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        while (_syncObjects.Keys.FirstOrDefault(key => !entries.ContainsKey(key)) is { } next)
        {
            var type = _syncObjects[next];
            var entry = new JsonObject();
            if (type.IsGenericTypeDefinition)
                entry["typeParameters"] = new JsonArray(type.GetGenericArguments().Select(parameter => (JsonNode)parameter.Name).ToArray());
            var members = new JsonObject();
            foreach (var member in reader.Members(type))
                members[member.Name] = Entry(member);
            entry["members"] = members;
            entries[next] = entry;
        }

        return entries;
    }

    // [SyncMethod] methods by name, each with the signatures its overloads have: what a delegate member can name.
    public JsonObject Methods(Type componentType)
    {
        var methods = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        for (var type = componentType; type is not null; type = type.BaseType)
        {
            foreach (var method in type.GetMethods(InstanceMethods | BindingFlags.DeclaredOnly))
            {
                if (!method.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == SyncMethodAttribute))
                    continue;
                if (Signature(method) is not { } signature)
                    continue;
                if (!methods.TryGetValue(method.Name, out var signatures))
                    methods[method.Name] = signatures = new SortedSet<string>(StringComparer.Ordinal);
                signatures.Add(signature);
            }
        }

        var entry = new JsonObject();
        foreach (var (name, signatures) in methods)
            entry[name] = new JsonArray(signatures.Select(signature => (JsonNode)signature).ToArray());
        return entry;
    }

    // "(A,B)" for a method returning nothing, "(A)->R" otherwise. Null when a parameter type cannot be loaded.
    private string? Signature(MethodInfo? method)
    {
        if (method is null)
            return null;
        try
        {
            var parameters = string.Join(",", method.GetParameters().Select(parameter => CatalogGenerator.Use(parameter.ParameterType, names, usedTypes)));
            var returns = method.ReturnType.FullName == "System.Void" ? "" : "->" + CatalogGenerator.Use(method.ReturnType, names, usedTypes);
            return $"({parameters}){returns}";
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (TypeLoadException)
        {
            return null;
        }
    }

    private static Type Definition(Type type) => type.IsGenericType && !type.IsGenericTypeDefinition ? type.GetGenericTypeDefinition() : type;

    // A sync object by its declaring types and its own name, with every generic argument at the end
    // (ValueGradientDriver.Point<T>): nested structures of different components share short names.
    private string SyncObjectName(Type type)
    {
        var chain = new List<string>();
        for (var current = type; current is not null; current = current.DeclaringType)
            chain.Insert(0, EngineTypeNames.BareName(current));
        var arguments = type.IsGenericType ? type.GetGenericArguments() : [];
        foreach (var argument in arguments)
            CatalogGenerator.Use(argument, names, usedTypes);
        var name = string.Join(".", chain);
        return arguments.Length == 0 ? name : $"{name}<{string.Join(",", arguments.Select(names.Text))}>";
    }
}
