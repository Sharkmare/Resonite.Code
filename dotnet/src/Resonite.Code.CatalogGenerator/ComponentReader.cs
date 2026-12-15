using System.Reflection;

namespace Resonite.Code.CatalogGenerator;

// ValueType: a field's value; a delegate's delegate type; a struct's sync object; the element member type of a
// dictionary, bag or struct list. KeyType: a dictionary's key.
internal sealed record GeneratedMember(string Name, string Kind, Type? ValueType, Type? Target, bool NonPersistent, Type? KeyType = null);

// Reads a component the way the engine builds its member table (WorkerInitializer.GatherWorkerFields and
// Initialize) and classifies each member by the sync element it is.
internal sealed class ComponentReader(EngineTypeNames names)
{
    private const string WorkerType = "FrooxEngine.Worker";
    private const string SyncMemberInterface = "FrooxEngine.ISyncMember";
    private const string NameOverrideAttribute = "FrooxEngine.NameOverride";
    private const string NonPersistentAttribute = "FrooxEngine.NonPersistent";
    private const string FieldSuffix = "_Field";

    // Checked from the member's own type down its base types; the first definition found decides. Order
    // matters where one derives from another: FieldDrive is a SyncRef, SyncDelegate and SyncType are fields.
    private static readonly (string Definition, string Kind)[] Kinds =
    [
        ("FrooxEngine.FieldDrive`1", "drive"),
        ("FrooxEngine.DriveRef`1", "drive"),
        ("FrooxEngine.SyncDelegate`1", "delegate"),
        ("FrooxEngine.SyncType", "type"),
        ("FrooxEngine.SyncRef`1", "reference"),
        ("FrooxEngine.RawOutput`1", "computed"),
        ("FrooxEngine.SyncField`1", "field"),
        ("FrooxEngine.SyncFieldList`1", "list"),
        ("FrooxEngine.SyncRefList`1", "referenceList"),
        ("FrooxEngine.SyncAssetList`1", "referenceList"),
        ("FrooxEngine.AutoSyncRefList`1", "referenceList"),
        ("FrooxEngine.SyncRelayList`1", "referenceList"),
        ("FrooxEngine.SyncDelegateList`1", "delegateList"),
        ("FrooxEngine.SyncTypeList", "typeList"),
        ("FrooxEngine.SyncArrayBase`1", "array"),
        ("FrooxEngine.RawArray`1", "array"),
        ("FrooxEngine.SyncDictionary`2", "dictionary"),
        ("FrooxEngine.SyncBagBase`2", "bag"),
        ("FrooxEngine.SyncList`1", "structList"),
        ("FrooxEngine.SyncObject", "struct"),
        ("FrooxEngine.SyncTime", "struct"),
        ("FrooxEngine.SyncPlayback", "playback"),
        ("FrooxEngine.SyncVar", "struct"),
        ("FrooxEngine.LinkTarget", "struct"),
    ];

    public List<string> Unclassified { get; } = [];

    // skip names members to leave out unread, such as a node binding's ports.
    public IReadOnlyList<GeneratedMember> Members(Type workerType, IReadOnlySet<string>? skip = null)
    {
        var members = new List<GeneratedMember>();
        foreach (var field in SyncMemberFields(workerType))
        {
            if (skip is not null && skip.Contains(MemberName(field)))
                continue;
            var member = Element(field.FieldType) with { Name = MemberName(field), NonPersistent = HasAttribute(field, NonPersistentAttribute) };
            if (member.Kind.Length == 0)
            {
                Unclassified.Add($"{names.Text(workerType)}.{field.Name}: {field.FieldType.FullName ?? field.FieldType.Name}");
                member = member with { Kind = "struct" };
            }

            members.Add(member);
        }

        return members;
    }

    // Worker.Version: a component that overrides it returns a constant. Null when the getter is not one.
    public static int? Version(Type workerType)
    {
        for (var type = workerType; type is not null && type.FullName != WorkerType; type = type.BaseType)
        {
            var property = type.GetProperty("Version", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (property?.GetMethod?.GetMethodBody()?.GetILAsByteArray() is { } body)
                return ConstantReturned(body);
        }

        return 0;
    }

    private static IEnumerable<FieldInfo> SyncMemberFields(Type workerType)
    {
        var chain = new List<Type>();
        for (var type = workerType; type is not null && type.FullName != WorkerType; type = type.BaseType)
            chain.Insert(0, type);
        foreach (var type in chain)
            foreach (var field in type.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (IsSyncMember(field))
                    yield return field;
    }

    // WorkerInitializer.IsValidField: a readonly field of a concrete ISyncMember type.
    private static bool IsSyncMember(FieldInfo field) =>
        field.IsInitOnly && !field.FieldType.IsInterface
        && field.FieldType.GetInterfaces().Any(face => face.FullName == SyncMemberInterface);

    private static string MemberName(FieldInfo field)
    {
        var rename = field.GetCustomAttributesData().FirstOrDefault(attribute => attribute.AttributeType.FullName == NameOverrideAttribute);
        if (rename?.ConstructorArguments.FirstOrDefault().Value is string overridden)
            return overridden;
        var name = field.Name;
        return name.EndsWith(FieldSuffix, StringComparison.Ordinal) && name != FieldSuffix ? name[..name.LastIndexOf(FieldSuffix, StringComparison.Ordinal)] : name;
    }

    private static bool HasAttribute(MemberInfo member, string fullName) =>
        member.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == fullName);

    // A member type classified by the sync element it is, nameless. Kind is empty for a type of no known kind.
    public GeneratedMember Element(Type memberType)
    {
        foreach (var (definition, kind) in Kinds)
        {
            if (FindBase(memberType, definition) is not { } found)
                continue;
            var arguments = found.IsGenericType ? found.GetGenericArguments() : [];
            var member = new GeneratedMember("", kind, null, null, false);
            return (definition, kind) switch
            {
                ("FrooxEngine.FieldDrive`1", _) => member with { ValueType = arguments[0] },
                ("FrooxEngine.DriveRef`1" or "FrooxEngine.SyncRef`1", _) => member with { Target = arguments[0] },
                ("FrooxEngine.SyncRefList`1" or "FrooxEngine.AutoSyncRefList`1" or "FrooxEngine.SyncRelayList`1", _) => member with { Target = arguments[0] },
                ("FrooxEngine.SyncAssetList`1", _) => member with { Target = AssetProvider(memberType, arguments[0]) },
                ("FrooxEngine.SyncDictionary`2", _) => member with { KeyType = arguments[0], ValueType = arguments[1] },
                ("FrooxEngine.SyncBagBase`2", _) => member with { ValueType = arguments[1] },
                ("FrooxEngine.SyncObject", _) => member with { ValueType = memberType },
                (_, "field" or "list" or "array" or "delegate" or "delegateList" or "structList") => member with { ValueType = arguments[0] },
                _ => member,
            };
        }

        return new GeneratedMember("", "", null, null, false);
    }

    private static Type? FindBase(Type type, string definition)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var name = current.IsGenericType ? current.GetGenericTypeDefinition().FullName : current.FullName;
            if (name == definition)
                return current;
        }

        return null;
    }

    // SyncAssetList<A> holds AssetRef<A>, which points at an IAssetProvider<A>.
    private static Type AssetProvider(Type memberType, Type asset)
    {
        var provider = memberType.Assembly.GetType("FrooxEngine.IAssetProvider`1")
            ?? throw new EngineInstallException("FrooxEngine has no IAssetProvider<A>");
        return provider.MakeGenericType(asset);
    }

    private static int? ConstantReturned(byte[] body)
    {
        const byte Return = 0x2A;
        const byte LoadMinusOne = 0x15;
        const byte LoadZero = 0x16;
        const byte LoadEight = 0x1E;
        const byte LoadShort = 0x1F;
        const byte LoadInt = 0x20;
        if (body.Length == 2 && body[1] == Return && body[0] is >= LoadMinusOne and <= LoadEight)
            return body[0] - LoadZero;
        if (body.Length == 3 && body[0] == LoadShort && body[2] == Return)
            return (sbyte)body[1];
        if (body.Length == 6 && body[0] == LoadInt && body[5] == Return)
            return BitConverter.ToInt32(body, 1);
        return null;
    }
}
