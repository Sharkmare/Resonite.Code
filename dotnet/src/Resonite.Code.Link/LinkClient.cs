using System.Text.Json;
using System.Text.Json.Nodes;
using ResoniteLink;

namespace Resonite.Code.Link;

public sealed record PushResult(string RootId, int Operations, int DeferredMembers, IReadOnlyList<string> SkippedGraphs);

/// <summary>One connection to a ResoniteLink session, always on localhost, where the host listens.</summary>
public sealed class LinkClient : IDisposable
{
    private readonly LinkInterface _link;

    private LinkClient(LinkInterface link, SessionData session)
    {
        _link = link;
        Session = session;
    }

    public SessionData Session { get; }

    // LinkInterface leaves a request waiting forever when its connection drops, so every answer has a deadline.
    public static TimeSpan AnswerTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public static async Task<LinkClient> Connect(int port, CancellationToken cancellation)
    {
        var link = new LinkInterface();
        try
        {
            await link.Connect(new Uri($"ws://localhost:{port}/"), cancellation).ConfigureAwait(false);
            var session = await Answer(link.GetSessionData());
            if (!session.Success)
                throw new LinkException($"ResoniteLink on port {port} refused requestSessionData: {session.ErrorInfo}");
            return new LinkClient(link, session);
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    // Runs the plan; on any failed operation the root slot is removed again, so a push lands whole or not at all.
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
            await Answer(_link.RemoveSlot(new RemoveSlot { SlotID = plan.RootId }));
            throw new LinkException("the push failed and was removed again:\n  " + string.Join("\n  ", failures));
        }

        return new PushResult(plan.RootId, plan.Operations.Count, plan.Deferred.Count, plan.SkippedGraphs);
    }

    public async Task<Slot> ReadSlot(string slotId)
    {
        var data = await Answer(_link.GetSlotData(new GetSlot { SlotID = slotId, Depth = -1, IncludeComponentData = true }));
        if (!data.Success)
            throw new LinkException($"getSlot {slotId} failed: {data.ErrorInfo}");
        return data.Data;
    }

    // The slot as ResoniteLink JSON, the form ObjectReader reads.
    public async Task<JsonObject> ReadSlotJson(string slotId) =>
        (JsonObject)JsonSerializer.SerializeToNode(await ReadSlot(slotId).ConfigureAwait(false), LinkInterface.SerializationOptions)!;

    public async Task RemoveSlot(string slotId)
    {
        var response = await Answer(_link.RemoveSlot(new RemoveSlot { SlotID = slotId }));
        if (!response.Success)
            throw new LinkException($"removeSlot {slotId} failed: {response.ErrorInfo}");
    }

    public void Dispose() => _link.Dispose();

    private static async Task<T> Answer<T>(Task<T> request)
    {
        try
        {
            return await request.WaitAsync(AnswerTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new LinkException($"ResoniteLink did not answer within {AnswerTimeout.TotalSeconds:0} s");
        }
    }

    // The operations are built as JSON and read into the package's own message types, so the wire format is the
    // package's and the plan stays plain data a test can read.
    public static List<DataModelOperation> ToMessages(JsonArray operations) =>
        operations.Select(operation => (DataModelOperation)JsonSerializer.Deserialize<Message>(operation!.ToJsonString(), LinkInterface.SerializationOptions)!).ToList();

    private async Task<BatchResponse> RunBatch(JsonArray operations) =>
        await Answer(_link.RunDataModelOperationBatch(ToMessages(operations)));

    private static List<string> Failures(JsonArray operations, BatchResponse batch)
    {
        var failures = new List<string>();
        if (!batch.Success)
            failures.Add($"batch: {batch.ErrorInfo}");
        var responses = batch.Responses ?? [];
        for (var index = 0; index < responses.Count; index++)
        {
            if (responses[index].Success)
                continue;
            var operation = index < operations.Count ? operations[index] : null;
            failures.Add($"{operation?["$type"]} {operation?["data"]?["id"] ?? operation?["data"]?["componentType"]}: {responses[index].ErrorInfo}");
        }

        if (responses.Count < operations.Count && failures.Count == 0)
            failures.Add($"{operations.Count} operations sent and {responses.Count} answered");
        return failures;
    }

    private async Task<JsonArray> DeferredOperations(PushPlan plan)
    {
        var memberIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var componentId in plan.Deferred.SelectMany(member => member.Targets).Select(target => target.ComponentId).Distinct())
        {
            var data = await Answer(_link.GetComponentData(new GetComponent { ComponentID = componentId }));
            if (!data.Success)
                throw new LinkException($"getComponent {componentId} failed: {data.ErrorInfo}");
            foreach (var (name, member) in data.Data.Members)
                AddMemberIds(memberIds, componentId + "." + name, member);
        }

        var operations = new JsonArray();
        foreach (var deferred in plan.Deferred)
        {
            var member = (JsonObject)deferred.Member.DeepClone();
            foreach (var target in deferred.Targets)
            {
                if (!memberIds.TryGetValue(target.Placeholder, out var resolved))
                    throw new LinkException($"{target.ComponentId} has no member {target.Member}");
                Replace(member, target.Placeholder, resolved);
            }

            operations.Add(new JsonObject
            {
                ["$type"] = "updateComponent",
                ["data"] = new JsonObject { ["id"] = deferred.ComponentId, ["members"] = new JsonObject { [deferred.MemberName] = member } },
            });
        }

        return operations;
    }

    /// <summary>A list element's members are keyed List[N].Member, the form ObjectPush gives their placeholders.</summary>
    private static void AddMemberIds(Dictionary<string, string> memberIds, string path, Member member)
    {
        memberIds[path] = member.ID;
        if (member is not SyncList list)
            return;
        for (var index = 0; index < list.Elements.Count; index++)
            if (list.Elements[index] is SyncObject element)
                foreach (var (name, inner) in element.Members)
                    memberIds[$"{path}[{index}].{name}"] = inner.ID;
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
