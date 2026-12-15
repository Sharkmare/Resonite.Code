using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

// A member holding a reference to a component member the text does not set. That member's ResoniteLink ID exists
// only once its component does, so the push reads it with getComponent and writes this member in a second batch,
// replacing each placeholder target ID with the ID read.
public sealed record DeferredMember(string ComponentId, string MemberName, JsonObject Member, IReadOnlyList<MemberTarget> Targets);

public sealed record MemberTarget(string Placeholder, string ComponentId, string Member);

public sealed record PushPlan(
    string RootId,
    JsonArray Operations,
    IReadOnlyDictionary<string, string> LinkIds,
    IReadOnlyList<DeferredMember> Deferred,
    IReadOnlyList<string> SkippedGraphs);

// Builds the ResoniteLink operations that create a checked object under a parent slot, as one batch.
//
// Every slot, component and referenced member gets an ID chosen here: ResoniteLinkService.AddSlot and AddComponent
// register a client ID as given, and WriteMemberData registers a member's ID before writing it. References inside
// one batch resolve at its end (ResoniteLinkUpdateContext.ProcessDeferredOperations), so their order is free; a
// parent slot is resolved at once, so a slot is always added before its children.
public sealed class ObjectPush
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
    private int _unnamed;

    private ObjectPush(Catalog catalog, ObjectModel model, string prefix)
    {
        _catalog = catalog;
        _model = model;
        _prefix = prefix;
    }

    public static string NewPrefix() => "RCode_" + Guid.NewGuid().ToString("N")[..8];

    // The text's own id, when the link ID was made by a push with this prefix.
    public static string? TextId(string linkId, string prefix) =>
        linkId.StartsWith(prefix + "_", StringComparison.Ordinal) && !linkId.StartsWith(prefix + "__", StringComparison.Ordinal)
            ? linkId[(prefix.Length + 1)..]
            : null;

    public static PushPlan Build(ObjectModel model, Catalog catalog, string parentSlotId, string prefix)
    {
        var push = new ObjectPush(catalog, model, prefix);
        push.NameElements(model.Root);
        push.CollectReferencedMembers(model.Root);
        push.AddSlot(model.Root, parentSlotId);
        return new PushPlan(push._slotIds[model.Root], push._operations, push._linkIds, push._deferred, push._skippedGraphs);
    }

    private string LinkId(string? textId) => textId is null ? $"{_prefix}__{++_unnamed}" : $"{_prefix}_{textId}";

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
            _skippedGraphs.Add(graph.Name);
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
            var written = Member(member);
            if (_referencedMembers.Contains((component, member.Member.Name)))
                written["id"] = MemberId(componentId, member.Member.Name);
            if (_memberTargets.Count > 0)
                _deferred.Add(new DeferredMember(componentId, member.Member.Name, written, [.. _memberTargets]));
            else
                members[member.Member.Name] = written;
        }

        _operations.Add(new JsonObject
        {
            ["$type"] = "addComponent",
            ["containerSlotId"] = slotId,
            ["data"] = new JsonObject { ["id"] = componentId, ["componentType"] = Encode(binding), ["members"] = members },
        });
    }

    private JsonObject Member(ObjectMemberValue member)
    {
        var definition = member.Member;
        switch (definition.Kind)
        {
            case MemberKind.Field:
                return LinkValues.Field(member.Value, definition.Type!, _catalog);
            case MemberKind.List:
                return LinkValues.List(((ListExpression)member.Value).Items.Select(item => LinkValues.Field(item, definition.Type!, _catalog)));
            case MemberKind.Reference or MemberKind.Drive:
                return ReferenceMember(member.Value);
            case MemberKind.ReferenceList:
                return LinkValues.List(((ListExpression)member.Value).Items.Select(ReferenceMember).ToList());
            default:
                throw new LinkException($"{definition.Name} is a {definition.Kind.ToString().ToLowerInvariant()} member, which a push cannot write yet");
        }
    }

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

    private string Encode(BoundComponent binding)
    {
        var encoded = binding.Definition.Encoded;
        return binding.Arguments.Count == 0 ? encoded : $"{encoded}<{string.Join(",", binding.Arguments.Select(EncodeType))}>";
    }

    private string EncodeType(TypeName type)
    {
        var bare = type with { Nullable = false };
        var text = TypeText.Format(bare);
        var encoded = _catalog.FindType(text)?.Encoded
            ?? (_catalog.FindComponent(type.Name, type.Arguments.Count) is { } component
                ? Encode(new BoundComponent(component, type.Arguments))
                : text);
        return type.Nullable ? encoded + "?" : encoded;
    }
}

internal static class ObjectPushTypes
{
    public static string SlotProperty(PropertyItem property) => ObjectPush.SlotFields[property.Name].Type;

    public static JsonNode? SlotDefault(string property) => ObjectPush.SlotFields[property].Default?.DeepClone();

    // One number written for Scale scales all three axes.
    public static Expression Expand(PropertyItem property)
    {
        if (property.Name != "Scale" || property.Value is not LiteralExpression uniform)
            return property.Value;
        var axis = new Argument(null, uniform, uniform.Position);
        return new CallExpression(new TypeName("float3", [], false, uniform.Position), [axis, axis, axis], uniform.Position);
    }
}
