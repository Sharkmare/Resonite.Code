using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

/// <summary>Compares an object as written with its read-back, each value reduced to the JSON a push writes, so euler(0, 90, 0) equals the quaternion it became.</summary>
public static class PushVerification
{
    /// <summary>Float fields travel as 32-bit floats; a value printed and parsed again may move in its last digit.</summary>
    private const double Tolerance = 1e-5;

    public static IReadOnlyList<string> Differences(ObjectModel source, ObjectModel readBack, Catalog catalog)
    {
        var differences = new List<string>();
        CompareSlot(source.Root, readBack.Root, source.Declaration.Name, catalog, differences);
        return differences;
    }

    /// <summary>The differences between a graph as pushed and its slot read back: every node slot, node component and drive proxy.</summary>
    public static IReadOnlyList<string> GraphDifferences(PushedGraph graph, JsonObject graphSlot)
    {
        var differences = new List<string>();
        var children = (graphSlot["children"] as JsonArray ?? []).OfType<JsonObject>()
            .ToDictionary(child => child["id"]?.GetValue<string>() ?? "", StringComparer.Ordinal);
        if (children.Count != graph.Nodes.Count)
            differences.Add($"graph {graph.Name}: {children.Count} node slot(s) read, {graph.Nodes.Count} pushed");
        foreach (var node in graph.Nodes)
        {
            if (!children.TryGetValue(node.SlotId, out var slot))
            {
                differences.Add($"graph {graph.Name}: node slot {node.SlotId} not read back");
                continue;
            }

            var types = (slot["components"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(component => component["componentType"]?.GetValue<string>() ?? "").ToList();
            if (!types.Contains(node.ComponentType))
                differences.Add($"graph {graph.Name}: {node.SlotId} holds no {node.ComponentType}");
            if (node.ProxyType is { } proxy && !types.Contains(proxy))
                differences.Add($"graph {graph.Name}: {node.SlotId} holds no {proxy}");
        }

        return differences;
    }

    /// <summary>A copy of a slot read back with the named descendant slots taken out, so an object compares without its graph slots.</summary>
    public static JsonObject WithoutSlots(JsonObject slot, IReadOnlySet<string> slotIds)
    {
        var copy = (JsonObject)slot.DeepClone();
        Prune(copy, slotIds);
        return copy;
    }

    private static void Prune(JsonObject slot, IReadOnlySet<string> slotIds)
    {
        if (slot["children"] is not JsonArray children)
            return;
        foreach (var child in children.OfType<JsonObject>().Where(child => slotIds.Contains(child["id"]?.GetValue<string>() ?? "")).ToList())
            children.Remove(child);
        foreach (var child in children.OfType<JsonObject>())
            Prune(child, slotIds);
    }

    private static void CompareSlot(ObjectSlot source, ObjectSlot readBack, string path, Catalog catalog, List<string> differences)
    {
        if (source.Name != readBack.Name)
            differences.Add($"{path}: named '{readBack.Name}', written '{source.Name}'");
        foreach (var property in source.Properties)
        {
            var read = readBack.Properties.FirstOrDefault(candidate => candidate.Name == property.Name);
            var type = ObjectPushTypes.SlotProperty(property);
            var expected = LinkValues.Field(ObjectPushTypes.Expand(property), type, catalog);
            if (read is null)
            {
                if (!JsonEquals(expected["value"], ObjectPushTypes.SlotDefault(property.Name)))
                    differences.Add($"{path}.{property.Name}: written {Describe(property.Value)}, read back at its default");
                continue;
            }

            if (!JsonEquals(expected, LinkValues.Field(ObjectPushTypes.Expand(read), type, catalog)))
                differences.Add($"{path}.{property.Name}: written {Describe(property.Value)}, read {Describe(read.Value)}");
        }

        if (source.Components.Count != readBack.Components.Count)
            differences.Add($"{path}: {readBack.Components.Count} component(s) read, {source.Components.Count} written");
        for (var index = 0; index < Math.Min(source.Components.Count, readBack.Components.Count); index++)
            CompareComponent(source.Components[index], readBack.Components[index], $"{path}/{TypeText.Format(source.Components[index].Type)}", catalog, differences);

        if (source.Children.Count != readBack.Children.Count)
            differences.Add($"{path}: {readBack.Children.Count} child slot(s) read, {source.Children.Count} written");
        for (var index = 0; index < Math.Min(source.Children.Count, readBack.Children.Count); index++)
            CompareSlot(source.Children[index], readBack.Children[index], $"{path}/{source.Children[index].Name}", catalog, differences);
    }

    private static void CompareComponent(ObjectComponent source, ObjectComponent readBack, string path, Catalog catalog, List<string> differences)
    {
        if (TypeText.Format(source.Type) != TypeText.Format(readBack.Type))
        {
            differences.Add($"{path}: read back as {TypeText.Format(readBack.Type)}");
            return;
        }

        foreach (var member in source.Members)
        {
            var read = readBack.Members.FirstOrDefault(candidate => candidate.Member.Name == member.Member.Name);
            if (read is null)
            {
                differences.Add($"{path}.{member.Member.Name}: written {Describe(member.Value)}, not read back");
                continue;
            }

            if (!Same(member.Member, member.Value, read.Value, catalog))
                differences.Add($"{path}.{member.Member.Name}: written {Describe(member.Value)}, read {Describe(read.Value)}");
        }
    }

    /// <summary>A read-back structure holds every member, so only the members the text set are compared; a dictionary or list must match whole</summary>
    private static bool Same(CatalogMember member, Expression written, Expression read, Catalog catalog)
    {
        switch (member.Kind)
        {
            case MemberKind.Field:
                return JsonEquals(LinkValues.Field(written, member.Type!, catalog), LinkValues.Field(read, member.Type!, catalog));
            case MemberKind.List or MemberKind.Array when written is ListExpression writtenItems && read is ListExpression readItems:
                return writtenItems.Items.Count == readItems.Items.Count
                    && writtenItems.Items.Zip(readItems.Items).All(pair => JsonEquals(LinkValues.Field(pair.First, member.Type!, catalog), LinkValues.Field(pair.Second, member.Type!, catalog)));
            case MemberKind.StructList when written is ListExpression writtenStructures && read is ListExpression readStructures:
                return writtenStructures.Items.Count == readStructures.Items.Count
                    && writtenStructures.Items.Zip(readStructures.Items).All(pair => Same(member.Value!, pair.First, pair.Second, catalog));
            case MemberKind.Struct or MemberKind.Playback when written is BlockExpression writtenBlock && read is BlockExpression readBlock:
                var members = catalog.SyncObjectMembers(member.Type!)!;
                // a playing playback's position moves with world time (SyncPlayback.ComputeRawPosition)
                var playing = member.Kind is MemberKind.Playback && writtenBlock.Entries.Any(entry => KeyOf(entry) == "Play" && Describe(entry.Value) == Describe(TrueLiteral));
                return writtenBlock.Entries.Where(entry => !(playing && KeyOf(entry) == "Position")).All(entry =>
                    readBlock.Entries.FirstOrDefault(candidate => KeyOf(candidate) == KeyOf(entry)) is { } readEntry
                    && Same(members[KeyOf(entry)], entry.Value, readEntry.Value, catalog));
            case MemberKind.Dictionary when written is BlockExpression writtenDictionary && read is BlockExpression readDictionary:
                return writtenDictionary.Entries.Count == readDictionary.Entries.Count
                    && writtenDictionary.Entries.All(entry =>
                        readDictionary.Entries.FirstOrDefault(candidate => KeyOf(candidate) == KeyOf(entry)) is { } readEntry
                        && Same(member.Value!, entry.Value, readEntry.Value, catalog));
            default:
                return Describe(written) == Describe(read);
        }
    }

    private static string KeyOf(BlockEntry entry) => Describe(entry.Key);

    private static readonly LiteralExpression TrueLiteral = new(LiteralKind.Boolean, true, default);

    private static string Describe(Expression value) => value switch
    {
        TypeOfExpression typeOf => $"typeof({TypeText.Format(typeOf.Type)})",
        BlockExpression block => "{ " + string.Join(", ", block.Entries.Select(entry => Describe(entry.Key) + (entry.IsAssignment ? " = " : ": ") + Describe(entry.Value))) + " }",
        ReferenceExpression reference => reference.ToString(),
        ListExpression list => "[" + string.Join(", ", list.Items.Select(Describe)) + "]",
        LiteralExpression { Kind: LiteralKind.Null } => "null",
        LiteralExpression literal => Convert.ToString(literal.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        NameExpression name => name.Name,
        BinaryExpression binary => $"{Describe(binary.Left)} {binary.Operator} {Describe(binary.Right)}",
        CallExpression call => $"{call.Type.Name}({string.Join(", ", call.Arguments.Select(argument => Describe(argument.Value)))})",
        _ => value.ToString(),
    };

    private static bool JsonEquals(JsonNode? left, JsonNode? right)
    {
        switch (left, right)
        {
            case (null, null):
                return true;
            case (JsonObject leftObject, JsonObject rightObject):
                return leftObject.Count == rightObject.Count && leftObject.All(pair => rightObject.ContainsKey(pair.Key) && JsonEquals(pair.Value, rightObject[pair.Key]));
            case (JsonArray leftArray, JsonArray rightArray):
                return leftArray.Count == rightArray.Count && leftArray.Zip(rightArray).All(pair => JsonEquals(pair.First, pair.Second));
            case (JsonValue leftValue, JsonValue rightValue):
                if (leftValue.TryGetValue<double>(out var leftNumber) && rightValue.TryGetValue<double>(out var rightNumber))
                    return Math.Abs(leftNumber - rightNumber) <= Tolerance * Math.Max(1, Math.Abs(leftNumber));
                if (leftValue.TryGetValue<decimal>(out var leftWhole) && rightValue.TryGetValue<decimal>(out var rightWhole))
                    return Math.Abs((double)(leftWhole - rightWhole)) <= Tolerance * Math.Max(1, Math.Abs((double)leftWhole));
                return leftValue.ToJsonString() == rightValue.ToJsonString();
            default:
                return false;
        }
    }
}
