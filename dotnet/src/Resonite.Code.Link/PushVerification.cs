using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

// Compares an object as written with the same object read back from a session. The read-back text holds every
// member the engine has; what is compared is the tree's shape and every value the source text sets, each reduced
// to the ResoniteLink JSON a push would write for it, so euler(0, 90, 0) equals the quaternion it became.
public static class PushVerification
{
    // Float fields travel as 32-bit floats; a value printed and parsed again may move in its last digit.
    private const double Tolerance = 1e-5;

    public static IReadOnlyList<string> Differences(ObjectModel source, ObjectModel readBack, Catalog catalog)
    {
        var differences = new List<string>();
        CompareSlot(source.Root, readBack.Root, source.Declaration.Name, catalog, differences);
        return differences;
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

            var same = member.Member.Kind switch
            {
                MemberKind.Field => JsonEquals(LinkValues.Field(member.Value, member.Member.Type!, catalog), LinkValues.Field(read.Value, member.Member.Type!, catalog)),
                MemberKind.List => JsonEquals(
                    LinkValues.List(((ListExpression)member.Value).Items.Select(item => LinkValues.Field(item, member.Member.Type!, catalog))),
                    LinkValues.List(((ListExpression)read.Value).Items.Select(item => LinkValues.Field(item, member.Member.Type!, catalog)))),
                _ => Describe(member.Value) == Describe(read.Value),
            };
            if (!same)
                differences.Add($"{path}.{member.Member.Name}: written {Describe(member.Value)}, read {Describe(read.Value)}");
        }
    }

    private static string Describe(Expression value) => value switch
    {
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
