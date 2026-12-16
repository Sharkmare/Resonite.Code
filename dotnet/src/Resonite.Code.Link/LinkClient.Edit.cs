using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using ResoniteLink;

namespace Resonite.Code.Link;

public sealed record EditResult(int NodesKept, int NodesAdded, int NodesRemoved, int MembersUpdated);

public sealed partial class LinkClient
{
    /// <summary>Reads the object at the slot, plans what the checked text changes in it and applies that in place.</summary>
    public async Task<EditResult> Edit(string slotId, CheckResult checkResult, Catalog catalog, string? prefix)
    {
        if (checkResult.Objects.Count != 1)
            throw new LinkException($"an edit takes one object, and the text holds {checkResult.Objects.Count}");
        var live = await ReadSlotJson(slotId).ConfigureAwait(false);
        var read = ObjectReader.Inspect(live, catalog, prefix);
        return await Edit(ObjectPush.BuildEdit(checkResult.Objects[0], checkResult, catalog, read, live, Guid.NewGuid().ToString("N")[..6])).ConfigureAwait(false);
    }

    /// <summary>Adds, then rewrites, then removes, so nothing goes while something still points at it.</summary>
    public async Task<EditResult> Edit(EditPlan plan)
    {
        if (plan.Additions.Count > 0)
            ThrowOnFailures("the edit's additions failed", Failures(plan.Additions, await RunBatch(plan.Additions).ConfigureAwait(false)));

        var memberIds = new Dictionary<string, string>(plan.KnownMemberIds, StringComparer.Ordinal);
        foreach (var componentId in plan.Deferred.SelectMany(member => member.Targets).Where(target => !memberIds.ContainsKey(target.Placeholder))
                     .Select(target => target.ComponentId).Distinct(StringComparer.Ordinal).ToList())
        {
            var data = await Answer(_link.GetComponentData(new GetComponent { ComponentID = componentId })).ConfigureAwait(false);
            if (!data.Success)
                throw new LinkException($"getComponent {componentId} failed: {data.ErrorInfo}");
            foreach (var (name, member) in data.Data.Members)
                AddMemberIds(memberIds, componentId + "." + name, member);
        }

        var updates = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var memberCount = 0;

        void Offer(string componentId, string name, JsonObject member)
        {
            if (plan.LiveMembers.TryGetValue(componentId, out var live) && LinkJson.Contains(member, live[name]))
                return;
            if (!updates.TryGetValue(componentId, out var members))
                updates[componentId] = members = [];
            members[name] = member;
            memberCount++;
        }

        foreach (var write in plan.Writes)
            foreach (var (name, member) in write.Members)
                Offer(write.ComponentId, name, (JsonObject)member!.DeepClone());
        foreach (var deferred in plan.Deferred)
        {
            var member = (JsonObject)deferred.Member.DeepClone();
            foreach (var target in deferred.Targets)
                Replace(member, target.Placeholder, memberIds.TryGetValue(target.Placeholder, out var resolved)
                    ? resolved
                    : throw new LinkException($"{target.ComponentId} has no member {target.Member}"));
            Offer(deferred.ComponentId, deferred.MemberName, member);
        }

        var operations = new JsonArray();
        foreach (var (componentId, members) in updates)
            operations.Add(new JsonObject { ["$type"] = "updateComponent", ["data"] = new JsonObject { ["id"] = componentId, ["members"] = members } });
        if (operations.Count > 0)
            ThrowOnFailures("the edit's member writes failed", Failures(operations, await RunBatch(operations).ConfigureAwait(false)));

        foreach (var slotId in plan.RemovedSlotIds)
            await RemoveSlot(slotId).ConfigureAwait(false);
        return new EditResult(plan.NodesKept, plan.NodesAdded, plan.NodesRemoved, memberCount);
    }

    private static void ThrowOnFailures(string what, List<string> failures)
    {
        if (failures.Count > 0)
            throw new LinkException($"{what}, and the session holds what was applied before them:\n  " + string.Join("\n  ", failures));
    }
}
