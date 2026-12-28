using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Resonite.Code.Link;

/// <summary>Compares a value an edit would write with the one a session holds.</summary>
internal static partial class LinkJson
{
    // Floats travel as 32-bit, so a value printed and parsed again may move in its last digit.
    private const double Tolerance = 1e-5;

    /// <summary>Whether the session's value holds all the wanted one says, bar ids and a slot field's type.</summary>
    public static bool Contains(JsonNode? wanted, JsonNode? live, bool whole = false)
    {
        whole = IsWhole(wanted, whole);
        switch (wanted)
        {
            case null:
                return live is null;
            case JsonObject wantedObject:
                return live is JsonObject liveObject && wantedObject.Where(pair => pair.Key != "id" && !(pair.Key == "$type" && !liveObject.ContainsKey("$type")))
                    .All(pair => Contains(pair.Value, liveObject[pair.Key], whole));
            case JsonArray wantedArray:
                return live is JsonArray liveArray && wantedArray.Count == liveArray.Count && wantedArray.Zip(liveArray).All(pair => Contains(pair.First, pair.Second, whole));
            case JsonValue wantedValue when live is JsonValue liveValue:
                if (TryNumber(wantedValue, out var wantedNumber) && TryNumber(liveValue, out var liveNumber))
                    return whole ? wantedValue.ToJsonString() == liveValue.ToJsonString() : Close(wantedNumber, liveNumber);
                return wantedValue.ToJsonString() == liveValue.ToJsonString();
            default:
                return false;
        }
    }

    public static bool IsWhole(JsonNode? node, bool inherited) =>
        node is JsonObject container && container["$type"] is JsonValue type && type.TryGetValue<string>(out var name)
            ? WholeType().IsMatch(name)
            : inherited;

    // Floats travel as 32-bit, hence the tolerance.
    public static bool Close(double wanted, double live) =>
        wanted == 0 && live == 0 ? double.IsNegative(wanted) == double.IsNegative(live) : Math.Abs(wanted - live) <= Tolerance * Math.Max(1, Math.Abs(wanted));

    [GeneratedRegex(@"^(s?byte|u?short|u?int|u?long)[234]?\??(\[\])?$")]
    private static partial Regex WholeType();

    /// <summary>A number is read from its JSON text, since a float and a double are different CLR types.</summary>
    private static bool TryNumber(JsonValue value, out double number)
    {
        number = 0;
        return value.GetValueKind() == System.Text.Json.JsonValueKind.Number
            && double.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number);
    }
}
