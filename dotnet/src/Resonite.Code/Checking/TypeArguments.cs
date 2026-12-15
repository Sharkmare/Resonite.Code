using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;

namespace Resonite.Code.Checking;

/// <summary>What a generic asks of its type arguments, the twin that takes them when it refuses them, and the finding that says so.</summary>
internal static class TypeArguments
{
    // A value generic and its object generic differ in one word: ValueField and ReferenceField, ValueEquals and ObjectEquals.
    private static readonly (string Value, string Other)[] TwinWords = [("Value", "Object"), ("Value", "Reference")];

    /// <summary>The constraints and validity of one generic, from a component or a node of the catalog.</summary>
    public sealed record Requirements(IReadOnlyList<string> Parameters, IReadOnlyDictionary<string, string>? Constraints, string? ValidWhen);

    public static Requirements Of(CatalogComponent component) => new(component.TypeParameters, component.TypeConstraints, component.ValidWhen);

    public static Requirements Of(CatalogNode node) => new(node.TypeParameters, node.TypeConstraints, node.ValidWhen);

    /// <summary>Adds an error when an argument breaks what the engine asks, a warning when a value type goes through an object generic, each naming the twin.</summary>
    public static void Check(string name, IReadOnlyList<string> arguments, Requirements requirements, Func<string, int, Requirements?> find,
        Catalog catalog, SourcePosition position, FindingList findings)
    {
        var written = $"{name}<{string.Join(", ", arguments)}>";
        if (Problem(requirements, arguments, catalog) is { } problem)
        {
            findings.Error(FindingCodes.TypeArgument, position, $"{written}: {problem}{Close(Twin(name, arguments, find, catalog))}");
            return;
        }

        if (!name.Contains("Value", StringComparison.Ordinal) && arguments.Any(argument => IsStruct(argument, catalog))
            && Twin(name, arguments, find, catalog) is { } valueTwin && valueTwin.Contains("Value", StringComparison.Ordinal))
            findings.Warning(FindingCodes.TypeArgument, position, $"{written} reads {string.Join(", ", arguments.Where(argument => IsStruct(argument, catalog)))}, a value type, through its object form{Close(valueTwin)}");
    }

    /// <summary>What is wrong with the arguments, in words, or null when the engine takes them.</summary>
    public static string? Problem(Requirements requirements, IReadOnlyList<string> arguments, Catalog catalog)
    {
        for (var index = 0; index < arguments.Count && index < requirements.Parameters.Count; index++)
        {
            var parameter = requirements.Parameters[index];
            var argument = arguments[index];
            var constraint = requirements.Constraints?.GetValueOrDefault(parameter);
            if (constraint is "unmanaged" or "struct" && (!IsStruct(argument, catalog) || argument.EndsWith('?')))
                return $"{parameter} takes a value type ({constraint}), and {argument} is not one";
            if (constraint == "class" && IsStruct(argument, catalog))
                return $"{parameter} takes a reference type (class), and {argument} is a value type";
        }

        // ReflectionExtensions.IsValidGenericType asks the generic's IsValidGenericType; LoadControl drops a type that fails it
        if (requirements.ValidWhen == "IsEnginePrimitive" && arguments.Count == 1 && !ValueShapes.IsValueTypeName(arguments[0], catalog))
            return $"{requirements.Parameters[0]} takes a type a field can hold (Coder<{requirements.Parameters[0]}>.IsEnginePrimitive), and {arguments[0]} is not one";
        return null;
    }

    /// <summary>The value or object twin of Name that takes the arguments, written with them, or null.</summary>
    public static string? Twin(string name, IReadOnlyList<string> arguments, Func<string, int, Requirements?> find, Catalog catalog)
    {
        if (name.Contains('.'))
            return null;
        foreach (var candidate in TwinNames(name))
            if (find(candidate, arguments.Count) is { } requirements && Problem(requirements, arguments, catalog) is null)
                return $"{candidate}<{string.Join(", ", arguments)}>";
        return null;
    }

    private static IEnumerable<string> TwinNames(string name)
    {
        foreach (var (value, other) in TwinWords)
        {
            if (Replaced(name, value, other) is { } toOther)
                yield return toOther;
            if (Replaced(name, other, value) is { } toValue)
                yield return toValue;
        }
    }

    private static string? Replaced(string name, string word, string replacement)
    {
        var at = name.IndexOf(word, StringComparison.Ordinal);
        return at < 0 ? null : name[..at] + replacement + name[(at + word.Length)..];
    }

    private static string Close(string? twin) => twin is null ? "" : $"; close: {twin}";

    /// <summary>A value type: what the catalog calls a value or an enum, nullable included, apart from string and Uri, which are classes.</summary>
    private static bool IsStruct(string argument, Catalog catalog) =>
        ValueShapes.IsValueTypeName(argument, catalog) && argument.TrimEnd('?') is not ("string" or "Uri");
}
