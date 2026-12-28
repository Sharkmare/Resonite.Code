using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

/// <summary>A reference to an unset member, written in a second batch once getComponent has read its ID.</summary>
public sealed record DeferredMember(string ComponentId, string MemberName, JsonObject Member, IReadOnlyList<MemberTarget> Targets);

public sealed record MemberTarget(string Placeholder, string ComponentId, string Member);

public sealed record PushPlan(
    string RootId,
    JsonArray Operations,
    IReadOnlyDictionary<string, string> LinkIds,
    IReadOnlyList<DeferredMember> Deferred,
    IReadOnlyList<string> SkippedGraphs,
    IReadOnlyList<PushedGraph>? Graphs = null);

/// <summary>A graph as pushed: its slot and, per node, the slot and components the engine should hold there.</summary>
public sealed record PushedGraph(string Name, string SlotId, IReadOnlyList<PushedNode> Nodes);

/// <summary>A node's slot with its node component type and, for a drive, its proxy type, both encoded.</summary>
public sealed record PushedNode(string SlotId, string ComponentType, string? ProxyType);

/// <summary>The ResoniteLink operations that build a checked object under a parent slot, as one batch.</summary>
// A batch resolves a parent slot at once, unlike references, so a slot goes before its children.
public sealed partial class ObjectPush
{
    internal static readonly Dictionary<string, (string Key, string Type, JsonNode? Default)> SlotFields = new(StringComparer.Ordinal)
    {
        ["Position"] = ("position", "float3", new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 }),
        ["Rotation"] = ("rotation", "floatQ", new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0, ["w"] = 1 }),
        ["Scale"] = ("scale", "float3", new JsonObject { ["x"] = 1, ["y"] = 1, ["z"] = 1 }),
        ["Active"] = ("isActive", "bool", JsonValue.Create(true)),
        ["Persistent"] = ("isPersistent", "bool", JsonValue.Create(true)),
        ["Tag"] = ("tag", "string", null),
        ["OrderOffset"] = ("orderOffset", "long", JsonValue.Create(0L)),
        ["Name"] = ("name", "string", JsonValue.Create("")),
    };

    private readonly Catalog _catalog;
    private readonly ObjectModel _model;
    private readonly string _prefix;
    private readonly JsonArray _operations = [];
    private readonly Dictionary<string, string> _linkIds = new(StringComparer.Ordinal);
    private readonly Dictionary<ObjectSlot, string> _slotIds = [];
    private readonly Dictionary<ObjectComponent, string> _componentIds = [];
    private readonly HashSet<(object Owner, string Member)> _referencedMembers = [];
    private readonly List<DeferredMember> _deferred = [];
    private readonly List<MemberTarget> _memberTargets = [];
    private readonly List<string> _skippedGraphs = [];
    private readonly List<PushedGraph> _pushedGraphs = [];
    private IReadOnlyDictionary<string, string> _idOverrides = new Dictionary<string, string>();
    private int _unnamed;

    private ObjectPush(Catalog catalog, ObjectModel model, string prefix)
    {
        _catalog = catalog;
        _model = model;
        _prefix = prefix;
    }

    public static string NewPrefix() => "RCode_" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>The text's own id, when the link ID was made by a push with this prefix.</summary>
    public static string? TextId(string linkId, string prefix) =>
        linkId.StartsWith(prefix + "_", StringComparison.Ordinal) && !linkId.StartsWith(prefix + "__", StringComparison.Ordinal)
            ? linkId[(prefix.Length + 1)..]
            : null;

    /// <summary>Graphs are lowered, laid out and pushed only when the check result is given.</summary>
    public static PushPlan Build(ObjectModel model, Catalog catalog, string parentSlotId, string prefix, CheckResult? checkResult = null)
    {
        var push = new ObjectPush(catalog, model, prefix);
        push.NameElements(model.Root);
        push.CollectReferencedMembers(model.Root);
        if (checkResult is not null)
            push.LayOutGraphs(model.Root, checkResult);
        push.AddSlot(model.Root, parentSlotId);
        return new PushPlan(push._slotIds[model.Root], push._operations, push._linkIds, push._deferred, push._skippedGraphs, push._pushedGraphs);
    }

    private string LinkId(string? textId) =>
        textId is null ? $"{_prefix}__{++_unnamed}" : _idOverrides.TryGetValue(textId, out var existing) ? existing : $"{_prefix}_{textId}";

    private static string MemberId(string ownerId, string member) => ownerId + "." + member;

    private void NameElements(ObjectSlot slot)
    {
        _slotIds[slot] = LinkId(slot.Id);
        if (slot.Id is not null)
            _linkIds[slot.Id] = _slotIds[slot];
        foreach (var component in slot.Components)
        {
            _componentIds[component] = LinkId(component.Id);
            if (component.Id is not null)
                _linkIds[component.Id] = _componentIds[component];
        }

        foreach (var child in slot.Children)
            NameElements(child);
    }

    private void CollectReferencedMembers(ObjectSlot slot)
    {
        foreach (var value in slot.Components.SelectMany(component => component.Members).Select(member => member.Value))
            foreach (var reference in References(value).Where(reference => reference.Members.Count > 0))
                if (_model.Elements.TryGetValue(reference.Id, out var element))
                    _referencedMembers.Add((Owner(element), reference.Members[0]));
        foreach (var child in slot.Children)
            CollectReferencedMembers(child);
    }

    private static IEnumerable<ReferenceExpression> References(Expression value) => value switch
    {
        ReferenceExpression reference => [reference],
        ListExpression list => list.Items.SelectMany(References),
        BlockExpression block => block.Entries.SelectMany(entry => References(entry.Value)),
        _ => [],
    };

    private static object Owner(ObjectElement element) => element switch
    {
        SlotElement slot => slot.Slot,
        ComponentElement component => component.Component,
        _ => element,
    };

    private void AddSlot(ObjectSlot slot, string parentId)
    {
        var slotId = _slotIds[slot];
        var data = new JsonObject
        {
            ["id"] = slotId,
            ["parent"] = LinkValues.Reference(parentId),
            ["name"] = new JsonObject { ["$type"] = "string", ["value"] = slot.Name },
        };
        foreach (var property in slot.Properties)
        {
            var (key, type, _) = SlotFields[property.Name];
            data[key] = LinkValues.Field(ObjectPushTypes.Expand(property), type, _catalog);
        }

        foreach (var (name, (key, type, defaultValue)) in SlotFields)
        {
            if (!_referencedMembers.Contains((slot, name)))
                continue;
            if (data[key] is not JsonObject field)
                data[key] = field = new JsonObject { ["$type"] = type, ["value"] = defaultValue?.DeepClone() };
            field["id"] = MemberId(slotId, name);
        }

        _operations.Add(new JsonObject { ["$type"] = "addSlot", ["data"] = data });
        foreach (var component in slot.Components)
            AddComponent(component, slotId);
        foreach (var graph in slot.Graphs)
        {
            if (_laidOut.TryGetValue(graph, out var layout))
                AddGraph(graph, layout, slotId);
            else
                _skippedGraphs.Add(graph.Name);
        }
        foreach (var child in slot.Children)
            AddSlot(child, slotId);
    }

    private void AddComponent(ObjectComponent component, string slotId)
    {
        var binding = component.Binding ?? throw new LinkException($"{TypeText.Format(component.Type)} is not in the catalog; check the object before pushing it");
        var componentId = _componentIds[component];
        var members = new JsonObject();
        foreach (var member in component.Members)
        {
            _memberTargets.Clear();
            var written = Member(member.Member, member.Value);
            if (_referencedMembers.Contains((component, member.Member.Name)))
                written["id"] = MemberId(componentId, member.Member.Name);
            WriteOrDefer(componentId, member.Member.Name, written, members, _deferred);
        }

        AddComponentOperation(slotId, componentId, Encode(binding), members);
    }

    // _memberTargets holds the placeholders the value was built with; a value holding any waits for the second batch.
    private void WriteOrDefer(string componentId, string name, JsonObject written, JsonObject members, List<DeferredMember> deferred)
    {
        if (_memberTargets.Count > 0)
            deferred.Add(new DeferredMember(componentId, name, written, [.. _memberTargets]));
        else
            members[name] = written;
    }

    private void AddComponentOperation(string slotId, string componentId, string componentType, JsonObject members) => _operations.Add(new JsonObject
    {
        ["$type"] = "addComponent",
        ["containerSlotId"] = slotId,
        ["data"] = new JsonObject { ["id"] = componentId, ["componentType"] = componentType, ["members"] = members },
    });

    /// <summary>The checker has held the value to the member's kind, so each case reads the shape it was given.</summary>
    internal JsonObject Member(CatalogMember definition, Expression value)
    {
        switch (definition.Kind)
        {
            case MemberKind.Field:
                return LinkValues.Field(value, definition.Type!, _catalog);
            case MemberKind.List:
                return LinkValues.List(((ListExpression)value).Items.Select(item => LinkValues.Field(item, definition.Type!, _catalog)));
            case MemberKind.Reference or MemberKind.Drive:
                return ReferenceMember(value);
            case MemberKind.ReferenceList:
                return LinkValues.List(((ListExpression)value).Items.Select(ReferenceMember).ToList());
            case MemberKind.Type:
                return TypeMember(value);
            case MemberKind.TypeList:
                return LinkValues.List(((ListExpression)value).Items.Select(TypeMember).ToList());
            case MemberKind.Array when ValueShapes.EncodableElements.ContainsKey(definition.Type!):
                throw new LinkException($"{definition.Name} is an array of {definition.Type}, and ResoniteLink has arrays of plain values only (Array_T), none of "
                    + $"{definition.Type}; a saved record carries it");
            case MemberKind.Array when ValueShapes.IsValueTypeName(definition.Type!, _catalog):
                var values = ((ListExpression)value).Items;
                if (values.Count > 0)
                    throw new LinkException($"{definition.Name} holds {values.Count} value(s), and a push writes arrays only as long as the component's own, which "
                        + "starts empty: " + GrowingArrayReason);
                return LinkValues.Array(definition.Type!, values, _catalog);
            case MemberKind.Playback:
                // ResoniteLinkTranslator.WritePlayback sets loop, speed and position, then plays or pauses
                var playback = new JsonObject { ["$type"] = LinkValues.PlaybackType };
                foreach (var entry in ((BlockExpression)value).Entries)
                {
                    var name = ((NameExpression)entry.Key).Name;
                    playback[LinkValues.PlaybackKey(name)] = LinkValues.Field(entry.Value, Catalog.PlaybackMembers[name].Type!, _catalog)["value"]!.DeepClone();
                }

                return playback;
            case MemberKind.Struct:
                var structMembers = _catalog.SyncObjectMembers(definition.Type!)!;
                var written = new JsonObject();
                foreach (var entry in ((BlockExpression)value).Entries)
                {
                    var name = ((NameExpression)entry.Key).Name;
                    written[name] = Member(structMembers[name], entry.Value);
                }

                return LinkValues.SyncObject(written);
            case MemberKind.StructList:
                return LinkValues.List(((ListExpression)value).Items.Select(item => Member(definition.Value!, item)).ToList());
            case MemberKind.Dictionary:
                return LinkValues.Dictionary(definition.KeyType!, _catalog,
                    ((BlockExpression)value).Entries.Select(entry => (KeyText(entry.Key), Member(definition.Value!, entry.Value))).ToList());
            case MemberKind.Delegate or MemberKind.DelegateList:
                throw new LinkException($"{definition.Name} is a delegate: ResoniteLink writes a delegate as a reference, which sets its target and never its method "
                    + "(ResoniteLinkTranslator.WriteMemberData, SyncDelegate's ISyncRef.Target), so a push cannot write one");
            case MemberKind.Array:
                throw new LinkException($"{definition.Name} is an array of {definition.Type}, and ResoniteLink has arrays of plain values only (Array_T)");
            default:
                throw new LinkException($"{definition.Name} is a {definition.Kind.ToString().ToLowerInvariant()} member, which a push cannot write");
        }
    }

    private JsonObject TypeMember(Expression value) =>
        LinkValues.TypeField(value is TypeOfExpression typeOf ? EncodeType(typeOf.Type) : null);

    /// <summary><c>Coder{K}.EncodeToString</c> writes an enum key by its name and a number in invariant form.</summary>
    private static string KeyText(Expression key) => key switch
    {
        NameExpression name => name.Name,
        LiteralExpression { Value: IFormattable number } => number.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        LiteralExpression literal => literal.Value?.ToString() ?? "",
        _ => throw new LinkException($"a dictionary key at {key.Position} is not a value"),
    };

    private JsonObject ReferenceMember(Expression value)
    {
        if (value is LiteralExpression { Kind: LiteralKind.Null })
            return LinkValues.Reference(null);
        var reference = (ReferenceExpression)value;
        var element = _model.Elements[reference.Id];
        var targetId = element switch
        {
            SlotElement slot => _slotIds[slot.Slot],
            ComponentElement component => _componentIds[component.Component],
            ExternalElement => throw new LinkException($"{reference} is an external, found in the world by path; a push cannot resolve externals yet"),
            _ => throw new LinkException($"{reference} names a graph, which a push does not create yet"),
        };
        if (reference.Members.Count == 0)
            return LinkValues.Reference(targetId);
        if (reference.ListIndex is { } listIndex)
        {
            // An element's members get IDs only when it is made, so the reference waits for the read-back
            var elementMember = $"{reference.Members[0]}[{listIndex}]" + (reference.Members.Count > 1 ? "." + reference.Members[1] : "");
            var placeholder = MemberId(targetId, elementMember);
            _memberTargets.Add(new MemberTarget(placeholder, targetId, elementMember));
            return LinkValues.Reference(placeholder);
        }

        if (reference.Members.Count > 1)
            throw new LinkException($"{reference} reaches into a structure member, which a push cannot write yet");

        var targetMember = reference.Members[0];
        var memberId = MemberId(targetId, targetMember);
        if (element is ComponentElement && !IsSetByText(element, targetMember))
            _memberTargets.Add(new MemberTarget(memberId, targetId, targetMember));
        return LinkValues.Reference(memberId);
    }

    private static bool IsSetByText(ObjectElement element, string member) =>
        element is ComponentElement component && component.Component.Members.Any(set => set.Member.Name == member);

    private string Encode(BoundComponent binding) => WithArguments(binding.Definition.Encoded, binding.Arguments.Select(EncodeType).ToList());

    /// <summary>EncodeType puts a nested type's arguments on its declaring type: <c>FieldDriveBase&lt;float&gt;+Proxy</c></summary>
    private static string WithArguments(string encoded, IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 0)
            return encoded;
        var text = $"<{string.Join(",", arguments)}>";
        var nested = encoded.IndexOf('+');
        return nested < 0 ? encoded + text : encoded.Insert(nested, text);
    }

    private string EncodeType(TypeName type)
    {
        var bare = type with { Nullable = false };
        var text = TypeText.Format(bare);
        var encoded = _catalog.FindType(text)?.Encoded
            ?? (_catalog.FindComponent(type.Name, type.Arguments.Count) is { } component
                ? Encode(new BoundComponent(component, type.Arguments))
                : _catalog.FindGenericType(type.Name, type.Arguments.Count) is { Encoded.Length: > 0 } generic
                    ? WithArguments(generic.Encoded, type.Arguments.Select(EncodeType).ToList())
                    : text);
        return type.Nullable ? encoded + "?" : encoded;
    }
}

internal static class ObjectPushTypes
{
    public static string SlotProperty(PropertyItem property) => ObjectPush.SlotFields[property.Name].Type;

    public static JsonNode? SlotDefault(string property) => ObjectPush.SlotFields[property].Default?.DeepClone();

    /// <summary>One number written for Scale scales all three axes.</summary>
    public static Expression Expand(PropertyItem property)
    {
        if (property.Name != "Scale" || property.Value is not LiteralExpression uniform)
            return property.Value;
        var axis = new Argument(null, uniform, uniform.Position);
        return new CallExpression(new TypeName("float3", [], false, uniform.Position), [axis, axis, axis], uniform.Position);
    }
}
