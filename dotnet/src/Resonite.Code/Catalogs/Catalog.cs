using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.Syntax;

namespace Resonite.Code.Catalogs;

public enum TypeKind
{
    Value,
    Enum,
    Reference,
}

public enum MemberKind
{
    Field,
    Reference,
    Drive,
    List,
    ReferenceList,
    Array,
    Delegate,
    Dictionary,
    Struct,
    Type,
    Computed,
    StructList,
    Bag,
    DelegateList,
    TypeList,
    Playback,
}

public sealed record CatalogType(string Name, TypeKind Kind, string Encoded, IReadOnlyList<string> Values, bool Flags, IReadOnlyList<string>? TypeParameters = null);

/// <summary>A member, its Type and Target in the component's type parameters; a drive has a Type for a field and a Target for another element, a collection describes its element as Value.</summary>
public sealed record CatalogMember(string Name, MemberKind Kind, string? Type, string? Target, bool NonPersistent = false,
    string? KeyType = null, CatalogMember? Value = null, string? Signature = null)
{
    public CatalogMember Map(Func<string?, string?> substitute) => this with
    {
        Type = substitute(Type),
        Target = substitute(Target),
        KeyType = substitute(KeyType),
        Signature = substitute(Signature),
        Value = Value?.Map(substitute),
    };
}

/// <summary>A structure of members inside a component (SyncObject): a UserRef, a gradient point, a blendshape entry.</summary>
public sealed record CatalogSyncObject(string Name, IReadOnlyList<string> TypeParameters, IReadOnlyDictionary<string, CatalogMember> Members);

/// <summary>A component the engine adds to the slot of a component it attaches, as When says.</summary>
public sealed record CatalogAttach(string Component, string When);

public sealed record CatalogComponent(
    string Name,
    string Encoded,
    IReadOnlyList<string> TypeParameters,
    int Version,
    IReadOnlyList<string> Implements,
    IReadOnlyDictionary<string, CatalogMember> Members,
    bool Complete = false,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Methods = null,
    IReadOnlyDictionary<string, string>? TypeConstraints = null,
    IReadOnlyList<string>? ValidTypes = null,
    string? ValidWhen = null,
    IReadOnlyList<CatalogAttach>? Attaches = null);

public sealed record RunnerBinding(string By, string Port);

public sealed record CatalogNode(
    string Name,
    string Encoded,
    IReadOnlyList<string> TypeParameters,
    IReadOnlyDictionary<string, string> Inputs,
    IReadOnlyDictionary<string, string> References,
    IReadOnlyDictionary<string, string> Outputs,
    IReadOnlyList<string> Operations,
    IReadOnlyList<string> ImpulseOutputs,
    RunnerBinding? Fires,
    bool IsVariable,
    string? Overload = null,
    IReadOnlyList<string>? ValidTypes = null,
    IReadOnlyDictionary<string, string>? TypeConstraints = null,
    IReadOnlyDictionary<string, CatalogMember>? NodeMembers = null,
    IReadOnlyList<string>? GlobalPorts = null,
    string? ValidWhen = null)
{
    public IReadOnlyDictionary<string, CatalogMember> Members => NodeMembers ?? EmptyMembers;

    /// <summary>The references a companion component fills (GlobalRef&lt;T&gt;); the rest point at another node.</summary>
    public IReadOnlyList<string> Globals => GlobalPorts ?? [];

    private static readonly IReadOnlyDictionary<string, CatalogMember> EmptyMembers = new Dictionary<string, CatalogMember>();
}

public sealed class CatalogException(string message) : Exception(message);

public sealed class Catalog
{
    public const string Format = "resonite-code-catalog";
    public const int FormatVersion = 1;

    private Catalog(string engineVersion, Dictionary<string, CatalogType> types, Dictionary<string, CatalogComponent> components, Dictionary<string, CatalogNode> nodes,
        Dictionary<string, CatalogSyncObject> syncObjects)
    {
        EngineVersion = engineVersion;
        Types = types;
        Components = components;
        Nodes = nodes;
        SyncObjects = syncObjects;
    }

    /// <summary>Keyed by declaring types and name, generic arguments last: "ValueGradientDriver.Point&lt;T&gt;".</summary>
    public IReadOnlyDictionary<string, CatalogSyncObject> SyncObjects { get; }

    /// <summary>SyncPlayback.InternalSave also writes MaxError, left at DEFAULT_MAX_ERROR; RawPosition is written as Position, the name ResoniteLink uses</summary>
    public const string PlaybackType = "SyncPlayback";

    public static IReadOnlyDictionary<string, CatalogMember> PlaybackMembers { get; } = new Dictionary<string, CatalogMember>(StringComparer.Ordinal)
    {
        ["Play"] = new("Play", MemberKind.Field, "bool", null),
        ["Loop"] = new("Loop", MemberKind.Field, "bool", null),
        ["Position"] = new("Position", MemberKind.Field, "float", null),
        ["Speed"] = new("Speed", MemberKind.Field, "float", null),
    };

    /// <summary>The members of the sync object a struct member's Type names, with its type arguments bound.</summary>
    public IReadOnlyDictionary<string, CatalogMember>? SyncObjectMembers(string type)
    {
        if (type == PlaybackType)
            return PlaybackMembers;
        var (name, arguments) = TypeText.Split(type);
        if (FindGeneric(SyncObjects, name, arguments.Count, entry => entry.TypeParameters.Count) is not { } syncObject)
            return null;
        return syncObject.Members.ToDictionary(pair => pair.Key,
            pair => pair.Value.Map(text => text is null ? null : TypeText.Substitute(text, syncObject.TypeParameters, arguments)), StringComparer.Ordinal);
    }

    public string EngineVersion { get; }

    public IReadOnlyDictionary<string, CatalogType> Types { get; }

    /// <summary>Keyed as written in the catalog: "BoxMesh", "ValueField&lt;T&gt;".</summary>
    public IReadOnlyDictionary<string, CatalogComponent> Components { get; }

    public IReadOnlyDictionary<string, CatalogNode> Nodes { get; }

    public static Catalog Load(string path) => Parse(File.ReadAllText(path));

    public static Catalog Parse(string json)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject ?? throw new CatalogException("a catalog is a JSON object");
        }
        catch (JsonException exception)
        {
            throw new CatalogException($"the catalog is not JSON: {exception.Message}");
        }

        if (root["format"]?.GetValue<string>() != Format)
            throw new CatalogException($"the catalog's format is not {Format}");
        var formatVersion = root["formatVersion"]?.GetValue<int>();
        if (formatVersion != FormatVersion)
            throw new CatalogException($"catalog format version {formatVersion} is not {FormatVersion}");

        var types = new Dictionary<string, CatalogType>(StringComparer.Ordinal);
        foreach (var (name, entry) in Entries(root, "types"))
        {
            var kind = Text(entry, "kind", name) switch
            {
                "value" => TypeKind.Value,
                "enum" => TypeKind.Enum,
                "reference" => TypeKind.Reference,
                var other => throw new CatalogException($"type {name} has the unknown kind {other}"),
            };
            var typeParameters = Strings(entry, "typeParameters");
            if (typeParameters.Count > 0)
                CheckKey(name, typeParameters);
            types[name] = new CatalogType(name, kind, Text(entry, "encoded", name), Strings(entry, "values"), entry["flags"]?.GetValue<bool>() ?? false,
                typeParameters.Count > 0 ? typeParameters : null);
        }

        var baseMembers = ReadMembers(root["componentBase"]?["members"] as JsonObject, "componentBase");
        var components = new Dictionary<string, CatalogComponent>(StringComparer.Ordinal);
        foreach (var (key, entry) in Entries(root, "components"))
        {
            var members = new Dictionary<string, CatalogMember>(baseMembers, StringComparer.Ordinal);
            foreach (var (memberName, member) in ReadMembers(entry["members"] as JsonObject, key))
                members[memberName] = member;
            var parameters = Strings(entry, "typeParameters");
            CheckKey(key, parameters);
            components[key] = new CatalogComponent(key, Text(entry, "encoded", key), parameters, entry["version"]?.GetValue<int>() ?? 0, Strings(entry, "implements"), members,
                entry["complete"]?.GetValue<bool>() ?? false, Methods(entry), entry["typeConstraints"] is null ? null : Ports(entry, "typeConstraints"),
                entry["validTypes"] is null ? null : Strings(entry, "validTypes"), entry["validWhen"]?.GetValue<string>(), Attaches(entry));
        }

        var nodes = new Dictionary<string, CatalogNode>(StringComparer.Ordinal);
        foreach (var (key, entry) in Entries(root, "nodes"))
        {
            var parameters = Strings(entry, "typeParameters");
            CheckKey(key, parameters);
            RunnerBinding? fires = null;
            if (entry["fires"] is JsonObject firesEntry)
                fires = new RunnerBinding(Text(firesEntry, "by", key), Text(firesEntry, "runner", key));
            nodes[key] = new CatalogNode(key, entry["encoded"]?.GetValue<string>() ?? "", parameters, Ports(entry, "inputs"), Ports(entry, "references"), Ports(entry, "outputs"),
                Strings(entry, "operations"), Strings(entry, "impulseOutputs"), fires, entry["variable"]?.GetValue<bool>() ?? false,
                entry["overload"]?.GetValue<string>(), entry["validTypes"] is null ? null : Strings(entry, "validTypes"),
                entry["typeConstraints"] is null ? null : Ports(entry, "typeConstraints"),
                entry["members"] is JsonObject nodeMembers ? ReadMembers(nodeMembers, key) : null, Strings(entry, "globals"), entry["validWhen"]?.GetValue<string>());
        }

        var syncObjects = new Dictionary<string, CatalogSyncObject>(StringComparer.Ordinal);
        foreach (var (key, entry) in Entries(root, "syncObjects"))
        {
            var parameters = Strings(entry, "typeParameters");
            CheckKey(key, parameters);
            syncObjects[key] = new CatalogSyncObject(key, parameters, ReadMembers(entry["members"] as JsonObject, key));
        }

        return new Catalog(root["engineVersion"]?.GetValue<string>() ?? "", types, components, nodes, syncObjects);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>>? Methods(JsonObject entry)
    {
        if (entry["methods"] is not JsonObject methods)
            return null;
        return methods.ToDictionary(pair => pair.Key,
            pair => (IReadOnlyList<string>)(pair.Value as JsonArray ?? []).Select(signature => signature!.GetValue<string>()).ToList(), StringComparer.Ordinal);
    }

    public static string KeyBaseName(string key)
    {
        var bracket = key.IndexOf('<');
        return bracket < 0 ? key : key[..bracket];
    }

    public CatalogComponent? FindComponent(string name, int argumentCount) => FindGeneric(Components, name, argumentCount, component => component.TypeParameters.Count);

    public CatalogNode? FindNode(string name, int argumentCount) => FindGeneric(Nodes, name, argumentCount, node => node.TypeParameters.Count);

    private ILookup<string, CatalogNode>? _overloads;

    /// <summary>The nodes of one overload group (NodeOverloadAttribute), which an operator is resolved among.</summary>
    public IEnumerable<CatalogNode> NodesInOverload(string group) =>
        (_overloads ??= Nodes.Values.Where(node => node.Overload is not null).ToLookup(node => node.Overload!, StringComparer.Ordinal))[group];

    public CatalogType? FindType(string name) => Types.GetValueOrDefault(name);

    /// <summary>A generic type by name and argument count: IValue&lt;T&gt; for IValue&lt;float&gt;.</summary>
    public CatalogType? FindGenericType(string name, int argumentCount) =>
        FindGeneric(Types, name, argumentCount, type => type.TypeParameters?.Count ?? 0);

    /// <summary>Every name a reference target may use: component names and what they implement.</summary>
    public bool KnowsTarget(string target) =>
        Components.Values.Any(component => ComponentDisplayName(component) == target || component.Implements.Contains(target)
            || (component.TypeParameters.Count == 0 && component.Name == target));

    public static string ComponentDisplayName(CatalogComponent component) => KeyBaseName(component.Name);

    private static T? FindGeneric<T>(IReadOnlyDictionary<string, T> entries, string name, int argumentCount, Func<T, int> parameterCount) where T : class
    {
        foreach (var (key, entry) in entries)
            if (KeyBaseName(key) == name && parameterCount(entry) == argumentCount)
                return entry;
        return null;
    }

    private static void CheckKey(string key, IReadOnlyList<string> parameters)
    {
        var expected = parameters.Count == 0 ? KeyBaseName(key) : $"{KeyBaseName(key)}<{string.Join(",", parameters)}>";
        if (key.Replace(" ", "") != expected)
            throw new CatalogException($"the key {key} does not match its typeParameters [{string.Join(", ", parameters)}]");
    }

    private static Dictionary<string, CatalogMember> ReadMembers(JsonObject? entries, string owner)
    {
        var members = new Dictionary<string, CatalogMember>(StringComparer.Ordinal);
        if (entries is null)
            return members;
        foreach (var (name, node) in entries)
        {
            if (node is not JsonObject member)
                throw new CatalogException($"member {owner}.{name} is not an object");
            members[name] = ReadMember(member, name, owner);
        }

        return members;
    }

    private static CatalogMember ReadMember(JsonObject member, string name, string owner)
    {
        {
            var kind = Text(member, "kind", $"{owner}.{name}") switch
            {
                "field" => MemberKind.Field,
                "reference" => MemberKind.Reference,
                "drive" => MemberKind.Drive,
                "list" => MemberKind.List,
                "referenceList" => MemberKind.ReferenceList,
                "array" => MemberKind.Array,
                "delegate" => MemberKind.Delegate,
                "dictionary" => MemberKind.Dictionary,
                "struct" => MemberKind.Struct,
                "type" => MemberKind.Type,
                "computed" => MemberKind.Computed,
                "structList" => MemberKind.StructList,
                "bag" => MemberKind.Bag,
                "delegateList" => MemberKind.DelegateList,
                "typeList" => MemberKind.TypeList,
                "playback" => MemberKind.Playback,
                var other => throw new CatalogException($"member {owner}.{name} has the unknown kind {other}"),
            };
            var type = member["type"]?.GetValue<string>() ?? (kind is MemberKind.Playback ? PlaybackType : null);
            var target = member["target"]?.GetValue<string>();
            if (kind is MemberKind.Field or MemberKind.List or MemberKind.Array && type is null)
                throw new CatalogException($"member {owner}.{name} of kind {kind} needs a type");
            if (kind is MemberKind.Reference or MemberKind.ReferenceList && target is null)
                throw new CatalogException($"member {owner}.{name} of kind {kind} needs a target");
            if (kind is MemberKind.Drive && type is null && target is null)
                throw new CatalogException($"member {owner}.{name} of kind {kind} needs a type or a target");
            var value = member["value"] is JsonObject element ? ReadMember(element, "", $"{owner}.{name}") : null;
            if (kind is MemberKind.Dictionary or MemberKind.StructList && value is null)
                throw new CatalogException($"member {owner}.{name} of kind {kind} needs a value");
            return new CatalogMember(name, kind, type, target, member["nonPersistent"]?.GetValue<bool>() ?? false,
                member["keyType"]?.GetValue<string>(), value, member["signature"]?.GetValue<string>());
        }
    }

    private static IEnumerable<(string Name, JsonObject Entry)> Entries(JsonObject root, string section)
    {
        if (root[section] is not JsonObject entries)
            yield break;
        foreach (var (name, node) in entries)
            yield return (name, node as JsonObject ?? throw new CatalogException($"{section}.{name} is not an object"));
    }

    private static string Text(JsonObject entry, string key, string owner) =>
        entry[key]?.GetValue<string>() ?? throw new CatalogException($"{owner} has no {key}");

    private static IReadOnlyList<CatalogAttach>? Attaches(JsonObject entry) =>
        entry["attaches"] is JsonArray array
            ? array.OfType<JsonObject>().Select(item => new CatalogAttach(item["component"]!.GetValue<string>(), item["when"]!.GetValue<string>())).ToList()
            : null;

    private static IReadOnlyList<string> Strings(JsonObject entry, string key) =>
        entry[key] is JsonArray array ? array.Select(item => item!.GetValue<string>()).ToList() : [];

    private static IReadOnlyDictionary<string, string> Ports(JsonObject entry, string key)
    {
        var ports = new Dictionary<string, string>(StringComparer.Ordinal);
        if (entry[key] is JsonObject entries)
            foreach (var (name, type) in entries)
                ports[name] = type!.GetValue<string>();
        return ports;
    }
}

/// <summary>A component of the catalog with its type parameters bound to a text's type arguments.</summary>
public sealed record BoundComponent(CatalogComponent Definition, IReadOnlyList<TypeName> Arguments)
{
    public string DisplayName => Arguments.Count == 0
        ? Catalog.KeyBaseName(Definition.Name)
        : $"{Catalog.KeyBaseName(Definition.Name)}<{string.Join(",", Arguments.Select(TypeText.Format))}>";

    public CatalogMember? Member(string name) =>
        Definition.Members.TryGetValue(name, out var member)
            ? member.Map(Substitute)
            : null;

    public IEnumerable<string> MemberNames => Definition.Members.Keys;

    public bool Implements(string target) =>
        DisplayName == target || Definition.Implements.Select(Substitute).Contains(target)
        || target is "Component" or "IComponent" or "IWorldElement" or "Worker";

    public string? Substitute(string? text) =>
        text is null ? null : TypeText.Substitute(text, Definition.TypeParameters, Arguments.Select(TypeText.Format).ToList());
}

public static class TypeText
{
    public static string Format(TypeName type)
    {
        var text = type.Arguments.Count == 0 ? type.Name : $"{type.Name}<{string.Join(",", type.Arguments.Select(Format))}>";
        return type.Nullable ? text + "?" : text;
    }

    /// <summary>"A.B&lt;x,C&lt;y&gt;&gt;" is ("A.B", ["x", "C&lt;y&gt;"]): a name and its top-level type arguments.</summary>
    public static (string Name, IReadOnlyList<string> Arguments) Split(string text)
    {
        var open = text.IndexOf('<');
        if (open < 0 || !text.EndsWith('>'))
            return (text, []);
        var arguments = new List<string>();
        var depth = 0;
        var start = open + 1;
        for (var index = start; index < text.Length - 1; index++)
        {
            depth += text[index] switch { '<' => 1, '>' => -1, _ => 0 };
            if (text[index] != ',' || depth != 0)
                continue;
            arguments.Add(text[start..index]);
            start = index + 1;
        }

        arguments.Add(text[start..^1]);
        return (text[..open], arguments);
    }

    /// <summary>Replaces whole-word parameter names: "IField&lt;T&gt;" with T = float3 is "IField&lt;float3&gt;".</summary>
    public static string Substitute(string text, IReadOnlyList<string> parameters, IReadOnlyList<string> arguments)
    {
        if (parameters.Count == 0)
            return text;
        var result = new System.Text.StringBuilder();
        var index = 0;
        while (index < text.Length)
        {
            if (!Lexer.IsIdentifierStart(text[index]))
            {
                result.Append(text[index++]);
                continue;
            }

            var start = index;
            while (index < text.Length && Lexer.IsIdentifierPart(text[index]))
                index++;
            var word = text[start..index];
            var position = IndexOf(parameters, word);
            result.Append(position >= 0 && position < arguments.Count ? arguments[position] : word);
        }

        return result.ToString();
    }

    private static int IndexOf(IReadOnlyList<string> items, string item)
    {
        for (var index = 0; index < items.Count; index++)
            if (items[index] == item)
                return index;
        return -1;
    }
}
