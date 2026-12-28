using System.Text.Json;
using System.Text.Json.Nodes;

namespace Resonite.Code.Link;

public sealed record PushResult(string RootId, int Operations, int DeferredMembers, IReadOnlyList<string> SkippedGraphs);

/// <summary>What a session says about itself when asked.</summary>
public sealed record LinkSession(string ResoniteVersion, string ResoniteLinkVersion, string UniqueSessionId);

/// <summary>One connection to a ResoniteLink session, always on localhost, where the host listens.</summary>
public sealed partial class LinkClient : IDisposable
{
    private readonly LinkConnection _connection;

    private LinkClient(LinkConnection connection, LinkSession session)
    {
        _connection = connection;
        Session = session;
    }

    public LinkSession Session { get; }

    // A silent peer never fails a request by itself, so every answer has a deadline.
    public static TimeSpan AnswerTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public static async Task<LinkClient> Connect(int port, CancellationToken cancellation)
    {
        var connection = await LinkConnection.Connect(port, cancellation).ConfigureAwait(false);
        try
        {
            var session = await connection.Request("requestSessionData", null, AnswerTimeout).ConfigureAwait(false);
            if (!Succeeded(session))
                throw new LinkException($"ResoniteLink on port {port} refused requestSessionData: {ErrorInfo(session)}");
            return new LinkClient(connection, new LinkSession(Text(session, "resoniteVersion"), Text(session, "resoniteLinkVersion"), Text(session, "uniqueSessionId")));
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // A failed operation removes the root slot again, so a push lands whole or not at all.
    public async Task<PushResult> Push(PushPlan plan)
    {
        var first = await RunBatch(plan.Operations).ConfigureAwait(false);
        var failures = Failures(plan.Operations, first);
        if (failures.Count == 0 && plan.Deferred.Count > 0)
        {
            var second = await DeferredOperations(plan).ConfigureAwait(false);
            failures.AddRange(Failures(second, await RunBatch(second).ConfigureAwait(false)));
        }

        if (failures.Count > 0)
        {
            await Request("removeSlot", writer => writer.WriteString("slotId", plan.RootId)).ConfigureAwait(false);
            throw new LinkException("the push failed and was removed again:\n  " + string.Join("\n  ", failures));
        }

        return new PushResult(plan.RootId, plan.Operations.Count, plan.Deferred.Count, plan.SkippedGraphs);
    }

    // The slot as ResoniteLink JSON, the form ObjectReader reads.
    public async Task<JsonObject> ReadSlotJson(string slotId)
    {
        var response = await Request("getSlot", writer =>
        {
            writer.WriteString("slotId", slotId);
            writer.WriteNumber("depth", -1);
            writer.WriteBoolean("includeComponentData", true);
        }).ConfigureAwait(false);
        if (!Succeeded(response))
            throw new LinkException($"getSlot {slotId} failed: {ErrorInfo(response)}");
        return (JsonObject)response["data"]!.DeepClone();
    }

    public async Task RemoveSlot(string slotId)
    {
        var response = await Request("removeSlot", writer => writer.WriteString("slotId", slotId)).ConfigureAwait(false);
        if (!Succeeded(response))
            throw new LinkException($"removeSlot {slotId} failed: {ErrorInfo(response)}");
    }

    public void Dispose() => _connection.Dispose();

    private static bool Succeeded(JsonObject response) => response["success"]?.GetValue<bool>() == true;

    private static string ErrorInfo(JsonObject response) => response["errorInfo"]?.GetValue<string>() ?? "no reason given";

    private static string Text(JsonObject response, string name) => response[name]?.GetValue<string>() ?? "";

    private Task<JsonObject> Request(string type, Action<Utf8JsonWriter>? writeFields) => _connection.Request(type, writeFields, AnswerTimeout);

    private Task<JsonObject> RunBatch(JsonArray operations) =>
        Request("dataModelOperationBatch", writer => LinkConnection.WriteNode(writer, "operations", operations));

    private static List<string> Failures(JsonArray operations, JsonObject batch)
    {
        var failures = new List<string>();
        if (!Succeeded(batch))
            failures.Add($"batch: {ErrorInfo(batch)}");
        var responses = batch["responses"] as JsonArray ?? [];
        for (var index = 0; index < responses.Count; index++)
        {
            if (Succeeded((JsonObject)responses[index]!))
                continue;
            var operation = index < operations.Count ? operations[index] : null;
            failures.Add($"{operation?["$type"]} {operation?["data"]?["id"] ?? operation?["data"]?["componentType"]}: {ErrorInfo((JsonObject)responses[index]!)}");
        }

        if (responses.Count < operations.Count && failures.Count == 0)
            failures.Add($"{operations.Count} operations sent and {responses.Count} answered");
        return failures;
    }

    private async Task<Dictionary<string, string>> ComponentMemberIds(string componentId)
    {
        var data = await Request("getComponent", writer => writer.WriteString("componentId", componentId)).ConfigureAwait(false);
        if (!Succeeded(data))
            throw new LinkException($"getComponent {componentId} failed: {ErrorInfo(data)}");
        var memberIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, member) in (JsonObject)data["data"]!["members"]!)
            AddMemberIds(memberIds, componentId + "." + name, (JsonObject)member!);
        return memberIds;
    }

    private async Task<JsonArray> DeferredOperations(PushPlan plan)
    {
        var memberIds = new Dictionary<string, string>(StringComparer.Ordinal);
        await AddTargetIds(memberIds, plan.Deferred.SelectMany(member => member.Targets)).ConfigureAwait(false);

        var operations = new JsonArray();
        foreach (var deferred in plan.Deferred)
        {
            var member = Resolved(deferred, memberIds);
            operations.Add(new JsonObject
            {
                ["$type"] = "updateComponent",
                ["data"] = new JsonObject { ["id"] = deferred.ComponentId, ["members"] = new JsonObject { [deferred.MemberName] = member } },
            });
        }

        return operations;
    }

    private async Task AddTargetIds(Dictionary<string, string> memberIds, IEnumerable<MemberTarget> targets)
    {
        foreach (var componentId in targets.Select(target => target.ComponentId).Distinct(StringComparer.Ordinal).ToList())
            foreach (var (path, id) in await ComponentMemberIds(componentId).ConfigureAwait(false))
                memberIds[path] = id;
    }

    private static JsonObject Resolved(DeferredMember deferred, Dictionary<string, string> memberIds)
    {
        var member = (JsonObject)deferred.Member.DeepClone();
        foreach (var target in deferred.Targets)
        {
            if (!memberIds.TryGetValue(target.Placeholder, out var resolved))
                throw new LinkException($"{target.ComponentId} has no member {target.Member}");
            Replace(member, target.Placeholder, resolved);
        }

        return member;
    }

    /// <summary>A list element's members are keyed List[N].Member, the form ObjectPush gives their placeholders.</summary>
    private static void AddMemberIds(Dictionary<string, string> memberIds, string path, JsonObject member)
    {
        if (member["id"]?.GetValue<string>() is { } id)
            memberIds[path] = id;
        if (member["$type"]?.GetValue<string>() != "list" || member["elements"] is not JsonArray elements)
            return;
        for (var index = 0; index < elements.Count; index++)
        {
            if (elements[index] is JsonObject { } fieldElement && fieldElement["$type"]?.GetValue<string>() != "syncObject" && fieldElement["id"]?.GetValue<string>() is { } elementId)
                memberIds[$"{path}[{index}]"] = elementId;
            if (elements[index] is JsonObject { } element && element["$type"]?.GetValue<string>() == "syncObject" && element["members"] is JsonObject inner)
                foreach (var (name, innerMember) in inner)
                    if (innerMember?["id"]?.GetValue<string>() is { } innerId)
                        memberIds[$"{path}[{index}].{name}"] = innerId;
        }
    }

    private static void Replace(JsonNode node, string placeholder, string resolved)
    {
        switch (node)
        {
            case JsonObject reference when reference["targetId"]?.GetValue<string>() == placeholder:
                reference["targetId"] = resolved;
                break;
            case JsonObject container:
                foreach (var (_, child) in container)
                    if (child is not null)
                        Replace(child, placeholder, resolved);
                break;
            case JsonArray items:
                foreach (var child in items)
                    if (child is not null)
                        Replace(child, placeholder, resolved);
                break;
        }
    }
}
