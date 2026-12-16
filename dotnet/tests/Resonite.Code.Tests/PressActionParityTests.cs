using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Resonite.Code.Catalogs;
using Resonite.Code.Ui;

namespace Resonite.Code.Tests;

/// <summary>Press actions match the components the engine's UIX builder attached for the same cases.</summary>
public sealed partial class PressActionParityTests
{
    private static readonly string[] BookkeepingMembers = ["persistent", "UpdateOrder", "Enabled"];

    // A member the engine's builder never sets, which a fresh component already holds as true.
    private static readonly string[] EngineDefaultsHeldTrue = ["HDR"];

    private sealed record Ref;

    private sealed class Targets : IPressTargets
    {
        private static readonly Dictionary<(string Id, string? Member), string> FieldTypes = new()
        {
            [("#section:slot", "ActiveSelf")] = "bool",
            [("#count", "Value")] = "int",
            [("#label", "Content")] = "string",
            [("#swatch", "Tint")] = "colorX",
        };

        public PressField Field(string targetId, string? member) =>
            FieldTypes.TryGetValue((targetId, member), out var type) ? new PressField(new Ref(), type) : throw new PressActionException($"no field {targetId} {member}");

        public object Slot(string targetId) => new Ref();
    }

    private static JsonObject Load(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.Root, "fixtures", "ui", name)))!.AsObject();

    public static TheoryData<string> CaseNames()
    {
        var names = new TheoryData<string>();
        foreach (var entry in Load("press_action_cases.json")["cases"]!.AsArray())
            names.Add(entry!["name"]!.GetValue<string>());
        return names;
    }

    [GeneratedRegex("^ID[0-9A-F]+$")]
    private static partial Regex RefId();

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CodeWritesWhatTheEngineBuilderAttached(string name)
    {
        var action = Load("press_action_cases.json")["cases"]!.AsArray().Single(entry => entry!["name"]!.GetValue<string>() == name)!["action"]!;
        var engine = Load("press_actions_engine.json")["captured"]![name]!["components"]!.AsArray();
        var written = PressActions.Write(action.DeepClone(), new Targets(), Catalog.Load(RepositoryPaths.TestCatalogPath), name);

        Assert.Equal(engine.Select(component => component!["type"]!.GetValue<string>()), written.Select(component => component.Type));
        foreach (var (component, live) in written.Zip(engine))
        {
            var members = live!["data"]!["members"]!.AsObject().Where(member => !BookkeepingMembers.Contains(member.Key)).ToDictionary(member => member.Key, member => member.Value);
            foreach (var (member, value) in component.Members)
                Assert.True(members.TryGetValue(member, out var engineValue), $"{component.Type}.{member} is not on the engine's component") ;
            foreach (var (member, value) in component.Members)
                AssertSame($"{component.Type}.{member}", value, members[member]);
            foreach (var (member, engineValue) in members.Where(member => component.Members.All(written => written.Key != member.Key)))
                Assert.True(IsUnset(engineValue) || (EngineDefaultsHeldTrue.Contains(member) && engineValue!.GetValue<bool>()),
                    $"the engine set {component.Type}.{member} to {engineValue?.ToJsonString()} and Code wrote nothing");
        }
    }

    private static bool IsUnset(JsonNode? value) => value is null || value.ToJsonString() is "null" or "false" or "0" or "\"ID0\"";

    private static void AssertSame(string what, object codeValue, JsonNode? engineValue)
    {
        if (codeValue is not string text)
        {
            Assert.True(engineValue is JsonValue reference && RefId().IsMatch(reference.GetValue<string>()) && reference.GetValue<string>() != "ID0", $"{what}: a reference, engine has {engineValue?.ToJsonString()}");
            return;
        }
        if (text.StartsWith("colorX(", StringComparison.Ordinal))
        {
            var channels = text["colorX(".Length..^1].Split(", ");
            foreach (var (channel, index) in new[] { "r", "g", "b", "a" }.Select((channel, index) => (channel, index)))
                Assert.Equal(float.Parse(channels[index], System.Globalization.CultureInfo.InvariantCulture), engineValue![channel]!.GetValue<float>(), 5);
            Assert.Equal(channels[4], engineValue!["profile"]!.GetValue<string>());
            return;
        }
        Assert.Equal(JsonNode.Parse(text)!.ToJsonString(), engineValue?.ToJsonString());
    }
}
