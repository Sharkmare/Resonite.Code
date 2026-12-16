using System.Text.Json;
using System.Text.Json.Nodes;

namespace Resonite.Code.Ui;

/// <summary>The names of one element type: its props and what it may carry.</summary>
public sealed record UiTypeNames(IReadOnlyList<string> Props, bool Container, bool Bind, bool Action);

/// <summary>The names a UIX spec may use, read from the file the UIX reader's host publishes.</summary>
public sealed class UiVocabulary
{
    public const string Format = "resonite-objects-uix-vocabulary";
    public const int FormatVersion = 1;

    private UiVocabulary(IReadOnlyDictionary<string, UiTypeNames> types, IReadOnlyList<string> styleKeys, IReadOnlyDictionary<string, IReadOnlyList<string>> valueTypes)
    {
        Types = types;
        StyleKeys = styleKeys;
        ValueTypes = valueTypes;
    }

    public IReadOnlyDictionary<string, UiTypeNames> Types { get; }

    public IReadOnlyList<string> StyleKeys { get; }

    /// <summary>The value types a type's valueType prop takes, for the types that have one.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ValueTypes { get; }

    public static UiVocabulary Load(string path) => Parse(File.ReadAllText(path));

    public static UiVocabulary Parse(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("the UI vocabulary is not a JSON object");
        if (root["format"]?.GetValue<string>() != Format || root["formatVersion"]?.GetValue<int>() != FormatVersion)
            throw new InvalidDataException($"the file is not a {Format} of version {FormatVersion}");
        var types = new Dictionary<string, UiTypeNames>(StringComparer.Ordinal);
        foreach (var (name, entry) in root["types"]?.AsObject() ?? throw new InvalidDataException("the UI vocabulary has no types"))
            types[name] = new UiTypeNames(Strings(entry?["props"]), entry?["container"]?.GetValue<bool>() ?? false, entry?["bind"]?.GetValue<bool>() ?? false, entry?["action"]?.GetValue<bool>() ?? false);
        var valueTypes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (name, list) in root["valueTypes"]?.AsObject() ?? [])
            valueTypes[name] = Strings(list);
        return new UiVocabulary(types, Strings(root["styleKeys"]), valueTypes);
    }

    private static List<string> Strings(JsonNode? node) =>
        (node as JsonArray ?? throw new InvalidDataException("the UI vocabulary is missing a list")).Select(item => item!.GetValue<string>()).ToList();
}
