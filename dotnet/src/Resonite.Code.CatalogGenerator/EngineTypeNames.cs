using System.Reflection;
using System.Text;

namespace Resonite.Code.CatalogGenerator;

// Two names for every engine type: the one a text writes (the key in a catalog) and the one a saved record
// writes (TypeManager.EncodeType).
internal sealed class EngineTypeNames
{
    // TypeHelper.TryGetAlias: the C# keyword names GetNiceName uses.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["System.Boolean"] = "bool",
        ["System.Byte"] = "byte",
        ["System.SByte"] = "sbyte",
        ["System.Int16"] = "short",
        ["System.UInt16"] = "ushort",
        ["System.Int32"] = "int",
        ["System.UInt32"] = "uint",
        ["System.Int64"] = "long",
        ["System.UInt64"] = "ulong",
        ["System.Single"] = "float",
        ["System.Double"] = "double",
        ["System.Decimal"] = "decimal",
        ["System.Char"] = "char",
        ["System.String"] = "string",
        ["System.Object"] = "object",
        ["System.Void"] = "void",
    };

    // GlobalTypeRegistry.Initialize registers these besides Coder.BaseEnginePrimitives and the quantities.
    private static readonly HashSet<string> RegisteredSystemTypes = new(StringComparer.Ordinal)
    {
        "System.Nullable`1", "System.Object", "System.Void", "System.Type", "System.Guid", "System.DateTimeKind",
        "System.DayOfWeek", "System.StringComparison", "System.IFormatProvider", "System.Globalization.NumberStyles",
        "System.Globalization.CultureInfo", "System.Net.HttpStatusCode", "System.Threading.Tasks.Task",
        "System.Threading.Tasks.Task`1", "System.Delegate", "System.Action", "System.Predicate`1",
        "System.Collections.IEnumerable", "System.Collections.ICollection", "System.Collections.IList",
        "System.Collections.IDictionary", "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.ICollection`1",
        "System.Collections.Generic.IList`1", "System.Collections.Generic.IDictionary`2",
        "System.Collections.Generic.IReadOnlyCollection`1", "System.Collections.Generic.IReadOnlyList`1",
        "System.Collections.Generic.IReadOnlyDictionary`2", "System.Collections.Generic.KeyValuePair`2",
        "Elements.Quantity.IQuantity", "Elements.Quantity.IQuantity`1", "Elements.Quantity.IQuantitySI", "Elements.Quantity.IQuantitySI`1",
    };

    // Coder.BaseEnginePrimitives, outside the Elements.Core vectors, matrices and colours added below.
    private static readonly HashSet<string> SystemPrimitives = new(StringComparer.Ordinal)
    {
        "System.Boolean", "System.Byte", "System.UInt16", "System.UInt32", "System.UInt64", "System.SByte", "System.Int16",
        "System.Int32", "System.Int64", "System.Single", "System.Double", "System.Decimal", "System.Char", "System.String",
        "System.Uri", "System.DateTime", "System.TimeSpan", "System.Half",
    };

    private static readonly string[] VectorElements = ["bool", "byte", "ushort", "uint", "ulong", "sbyte", "short", "int", "long", "float", "double"];

    private readonly HashSet<string> enginePrimitives;
    private readonly HashSet<Assembly> dataModelAssemblies;

    public EngineTypeNames(IEnumerable<Assembly> dataModelAssemblies)
    {
        this.dataModelAssemblies = dataModelAssemblies.ToHashSet();
        enginePrimitives = new HashSet<string>(SystemPrimitives, StringComparer.Ordinal);
        foreach (var element in VectorElements)
            for (var size = 2; size <= 4; size++)
                enginePrimitives.Add($"Elements.Core.{element}{size}");
        foreach (var name in new[] { "float2x2", "double2x2", "float3x3", "double3x3", "float4x4", "double4x4", "floatQ", "doubleQ", "color", "colorX", "color32", "RefID", "Rect", "BoundingBox", "dummy", "dummy`1" })
            enginePrimitives.Add($"Elements.Core.{name}");
    }

    public bool IsEnginePrimitive(Type type) => type.FullName is { } name && enginePrimitives.Contains(name);

    // The name a text writes: the engine's nice name without its namespace (ReflectionExtensions.GetNiceName),
    // with a nested type named alone.
    public string Text(Type type)
    {
        if (type.IsGenericParameter)
            return type.Name;
        if (type.IsArray)
            return Text(type.GetElementType()!) + "[]";
        if (type.IsByRef)
            return Text(type.GetElementType()!);
        if (IsNullable(type))
            return Text(type.GetGenericArguments()[0]) + "?";
        if (type.FullName is { } full && Aliases.TryGetValue(full, out var alias))
            return alias;
        var name = BareName(type);
        var own = type.IsGenericType ? OwnGenericArguments(type).ToList() : [];
        return own.Count == 0 ? name : $"{name}<{string.Join(",", own.Select(Text))}>";
    }

    // TypeManager.EncodeType: a system type by its alias, a data model type as [Assembly]Namespace.Name, a nested
    // type after its declaring type with '+', generic arguments in <> separated by ',' alone. Null when the type
    // is neither, which the engine refuses to encode.
    public string? Encoded(Type type, bool withArguments = true)
    {
        if (type.IsGenericParameter)
            return "";
        if (IsNullable(type))
            return Encoded(type.GetGenericArguments()[0]) is { } inner ? inner + "?" : null;

        var chain = new List<Type>();
        for (var current = type; current is not null; current = current.DeclaringType)
            chain.Insert(0, current);
        var arguments = type.IsGenericType ? type.GetGenericArguments() : [];
        var consumed = 0;
        var text = new StringBuilder();
        for (var index = 0; index < chain.Count; index++)
        {
            var part = chain[index];
            var own = part.IsGenericType ? part.GetGenericArguments().Length - consumed : 0;
            if (FormatOne(part) is not { } name)
                return null;
            if (index > 0)
                text.Append('+');
            text.Append(name);
            if (withArguments && own > 0)
            {
                var encodedArguments = new List<string>();
                for (var argument = consumed; argument < consumed + own; argument++)
                {
                    if (Encoded(arguments[argument]) is not { } encodedArgument)
                        return null;
                    encodedArguments.Add(encodedArgument);
                }

                text.Append('<').Append(string.Join(",", encodedArguments)).Append('>');
            }

            consumed += Math.Max(own, 0);
        }

        return text.ToString();
    }

    public static bool IsNullable(Type type) => type.IsGenericType && type.GetGenericTypeDefinition().FullName == "System.Nullable`1";

    public static string BareName(Type type)
    {
        var tick = type.Name.IndexOf('`');
        return tick < 0 ? type.Name : type.Name[..tick];
    }

    // The arguments a type adds to its declaring type's: List<T>.Enumerator has none of its own.
    public static IEnumerable<Type> OwnGenericArguments(Type type)
    {
        var all = type.GetGenericArguments();
        var inherited = type.DeclaringType is { IsGenericType: true } declaring ? declaring.GetGenericArguments().Length : 0;
        return all.Skip(inherited);
    }

    private string? FormatOne(Type part)
    {
        var definition = part.IsGenericType ? part.GetGenericTypeDefinition() : part;
        if (IsSystemType(definition))
        {
            var name = definition.IsGenericType ? definition.Name : Text(definition);
            var tick = name.IndexOf('`');
            return tick < 0 ? name : name[..tick];
        }

        if (!dataModelAssemblies.Contains(definition.Assembly))
            return null;
        if (definition.DeclaringType is not null)
            return BareName(definition);
        var fullName = definition.FullName!;
        var fullTick = fullName.IndexOf('`');
        return $"[{definition.Assembly.GetName().Name}]{(fullTick < 0 ? fullName : fullName[..fullTick])}";
    }

    private bool IsSystemType(Type definition)
    {
        if (definition.FullName is not { } name)
            return false;
        if (enginePrimitives.Contains(name) || RegisteredSystemTypes.Contains(name))
            return true;
        if (name.StartsWith("System.Action`", StringComparison.Ordinal) || name.StartsWith("System.Func`", StringComparison.Ordinal))
            return true;
        return definition.IsValueType && definition.Assembly.GetName().Name == "Elements.Quantity"
            && definition.GetInterfaces().Any(face => face.FullName == "Elements.Quantity.IQuantity");
    }
}
