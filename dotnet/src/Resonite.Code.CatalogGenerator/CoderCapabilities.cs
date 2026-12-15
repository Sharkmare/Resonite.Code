using System.Reflection;
using System.Reflection.Emit;

namespace Resonite.Code.CatalogGenerator;

// Which operations Elements.Core's Coder<T> supports for each type, read from its IL. The static constructor
// switches on typeof(T).Name and sets one delegate field per operation it supports (_add, _sub, _comparer, ...);
// each SupportsX getter tests some of those fields. A generic operator node is valid for T when its
// IsValidGenericType getter's SupportsX holds (ValueAdd<T>: Coder<T>.SupportsAddSub).
internal sealed class CoderCapabilities
{
    public const string CoderType = "Elements.Core.Coder`1";

    // typeof(T).Name of the System types in the switch, to the name a text writes.
    private static readonly Dictionary<string, string> SystemAliases = new(StringComparer.Ordinal)
    {
        ["Boolean"] = "bool", ["Byte"] = "byte", ["UInt16"] = "ushort", ["UInt32"] = "uint", ["UInt64"] = "ulong",
        ["SByte"] = "sbyte", ["Int16"] = "short", ["Int32"] = "int", ["Int64"] = "long", ["Single"] = "float",
        ["Double"] = "double", ["Decimal"] = "decimal", ["Char"] = "char", ["String"] = "string",
    };

    private readonly Dictionary<string, HashSet<string>> _fieldsByType;
    private readonly Dictionary<string, HashSet<string>> _fieldsByCapability;

    private CoderCapabilities(Dictionary<string, HashSet<string>> fieldsByType, Dictionary<string, HashSet<string>> fieldsByCapability)
    {
        _fieldsByType = fieldsByType;
        _fieldsByCapability = fieldsByCapability;
    }

    public IReadOnlyCollection<string> Types => _fieldsByType.Keys;

    public IReadOnlyCollection<string> Capabilities => _fieldsByCapability.Keys;

    // Null when the install has no Coder<T> or its IL is not the shape read here; the generator then lists no
    // valid types and reports it.
    public static CoderCapabilities? Read(EngineInstall install, IlReader il)
    {
        if (install.FindType(CoderType) is not { } coder)
            return null;
        var initializer = coder.GetConstructors(BindingFlags.Static | BindingFlags.NonPublic).FirstOrDefault();
        if (initializer is null || il.Read(initializer) is not { } body)
            return null;

        var fieldsByType = CaseFields(body);
        var fieldsByCapability = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var property in coder.GetProperties(BindingFlags.Public | BindingFlags.Static))
        {
            if (!property.Name.StartsWith("Supports", StringComparison.Ordinal) || property.GetMethod is not { } getter || il.Read(getter) is not { } getterBody)
                continue;
            var loaded = getterBody.Where(instruction => instruction.Code == OpCodes.Ldsfld && instruction.Name is not null).Select(instruction => instruction.Name!).ToHashSet(StringComparer.Ordinal);
            if (loaded.Count > 0)
                fieldsByCapability[property.Name] = loaded;
        }

        return fieldsByType.Count == 0 ? null : new CoderCapabilities(fieldsByType, fieldsByCapability);
    }

    // The text names of the types Coder<T> gives `capability` (SupportsAddSub), in the switch's order.
    public IReadOnlyList<string>? TypesWith(string capability) =>
        _fieldsByCapability.TryGetValue(capability, out var required)
            ? _fieldsByType.Where(pair => required.IsSubsetOf(pair.Value)).Select(pair => pair.Key).ToList()
            : null;

    // A string switch compiles to `ldstr "Name"; call op_Equality; brtrue CASE` tests, and each case ends with a
    // branch to the switch's common end. The fields a case stores are the operations that type supports.
    private static Dictionary<string, HashSet<string>> CaseFields(IReadOnlyList<IlInstruction> body)
    {
        var caseStarts = new Dictionary<int, string>();
        for (var index = 0; index + 2 < body.Count; index++)
        {
            if (body[index].Code == OpCodes.Ldstr && body[index + 1].Name == "op_Equality"
                && (body[index + 2].Code == OpCodes.Brtrue || body[index + 2].Code == OpCodes.Brtrue_S) && body[index + 2].Target is { } target)
                caseStarts.TryAdd(target, body[index].Name!);
        }

        var end = body.Where(instruction => instruction.Code == OpCodes.Br || instruction.Code == OpCodes.Br_S)
            .GroupBy(instruction => instruction.Target)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault();
        var offsets = body.Select((instruction, index) => (instruction.Offset, index)).ToDictionary(pair => pair.Offset, pair => pair.index);
        var fieldsByType = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (start, clrName) in caseStarts.OrderBy(pair => pair.Key))
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            for (var index = offsets[start]; index < body.Count; index++)
            {
                var instruction = body[index];
                if (instruction.Offset != start && caseStarts.ContainsKey(instruction.Offset))
                    break;
                if ((instruction.Code == OpCodes.Br || instruction.Code == OpCodes.Br_S) && instruction.Target == end)
                    break;
                if (instruction.Code == OpCodes.Stsfld && instruction.Name is not null)
                    fields.Add(instruction.Name);
            }

            fieldsByType[SystemAliases.GetValueOrDefault(clrName, clrName)] = fields;
        }

        return fieldsByType;
    }
}
