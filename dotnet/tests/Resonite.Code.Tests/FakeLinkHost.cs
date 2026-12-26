using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;

namespace Resonite.Code.Tests;

/// <summary>Answers as ResoniteLinkService does, so it proves the wire format, not that the engine accepts it.</summary>
internal sealed class FakeLinkHost : IDisposable
{
    private readonly TcpListener[] _listeners;
    private readonly Catalog _catalog;
    private readonly Dictionary<string, JsonObject> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (JsonObject Component, string SlotId)> _components = new(StringComparer.Ordinal);
    private readonly HashSet<string> _memberIds = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private int _allocated;

    public FakeLinkHost(Catalog catalog)
    {
        _catalog = catalog;
        _listeners = Listen();
        Port = ((IPEndPoint)_listeners[0].LocalEndpoint).Port;
        _slots["Root"] = new JsonObject { ["id"] = "Root", ["name"] = Field("string", "Root"), ["children"] = new JsonArray() };
        foreach (var listener in _listeners)
            _ = Task.Run(() => Serve(listener));
    }

    public int Port { get; }

    /// <summary>A component type the host refuses, as DecodeType refuses a type the engine does not have.</summary>
    public string? RefusedComponentType { get; set; }

    /// <summary>A component type the host accepts but leaves out of getSlot, as a component lost after a push.</summary>
    public string? UnreadComponentType { get; set; }

    /// <summary>A request type the host answers by dropping the connection.</summary>
    public string? DropOnRequestType { get; set; }

    public List<JsonObject> Received { get; } = [];

    public bool HasSlot(string id) => _slots.ContainsKey(id);

    public int SlotCount => _slots.Count;

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var listener in _listeners)
            listener.Stop();
    }

    // http.sys would listen on every address.
    private static TcpListener[] Listen()
    {
        while (true)
        {
            var first = new TcpListener(IPAddress.Loopback, 0);
            first.Start();
            try
            {
                var second = new TcpListener(IPAddress.IPv6Loopback, ((IPEndPoint)first.LocalEndpoint).Port);
                second.Start();
                return [first, second];
            }
            catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                first.Stop();
            }
            catch (SocketException)
            {
                return [first];
            }
        }
    }

    private static JsonObject Field(string type, string value) => new() { ["$type"] = type, ["value"] = value };

    private async Task Serve(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                    await Talk(await Upgrade(client.GetStream()));
            });
        }
    }

    private async Task<WebSocket> Upgrade(NetworkStream stream)
    {
        var request = new StringBuilder();
        var next = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(next, _stop.Token);
            request.Append((char)next[0]);
        }

        var key = request.ToString().Split("\r\n").Single(line => line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim();
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), _stop.Token);
        return WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
    }

    private async Task Talk(WebSocket socket)
    {
        var buffer = new byte[1 << 20];
        while (socket.State == WebSocketState.Open && !_stop.IsCancellationRequested)
        {
            var message = new MemoryStream();
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(buffer, _stop.Token);
                message.Write(buffer, 0, received.Count);
            }
            while (!received.EndOfMessage);
            if (received.MessageType == WebSocketMessageType.Close)
                return;

            var request = JsonNode.Parse(message.ToArray())!.AsObject();
            if (request["$type"]!.GetValue<string>() == DropOnRequestType)
            {
                socket.Abort();
                return;
            }

            JsonObject answer;
            lock (_slots)
            {
                Received.Add(request);
                answer = Handle(request);
            }

            answer["sourceMessageId"] = request["messageId"]?.GetValue<string>();
            await socket.SendAsync(Encoding.UTF8.GetBytes(answer.ToJsonString()), WebSocketMessageType.Text, true, _stop.Token);
        }
    }

    private JsonObject Handle(JsonObject request)
    {
        var type = request["$type"]!.GetValue<string>();
        if (type == "requestSessionData")
            return new JsonObject { ["$type"] = "sessionData", ["success"] = true, ["resoniteVersion"] = "fake", ["resoniteLinkVersion"] = "fake", ["uniqueSessionId"] = "fake-session" };
        if (type != "dataModelOperationBatch")
            return Operation(request);

        var responses = new JsonArray();
        var references = new List<string>();
        foreach (var operation in request["operations"]!.AsArray())
            responses.Add(Operation(operation!.AsObject(), references));
        foreach (var target in references.Where(target => !Resolves(target)))
            responses.Add(Error($"Reference target {target} cannot be resolved"));
        return new JsonObject { ["$type"] = "batchResponse", ["success"] = true, ["responses"] = responses };
    }

    private bool Resolves(string id) => _slots.ContainsKey(id) || _components.ContainsKey(id) || _memberIds.Contains(id);

    private static JsonObject Error(string text) => new() { ["$type"] = "response", ["success"] = false, ["errorInfo"] = text };

    private JsonObject Operation(JsonObject operation, List<string>? references = null)
    {
        references ??= [];
        var data = operation["data"]?.AsObject();
        switch (operation["$type"]!.GetValue<string>())
        {
            case "addSlot":
            {
                var id = data!["id"]?.GetValue<string>() ?? $"Reso_{++_allocated:X}";
                var parentId = data["parent"]!["targetId"]!.GetValue<string>();
                if (!_slots.TryGetValue(parentId, out var parent))
                    return Error("Parent slot can't be null");
                if (Resolves(id))
                    return Error($"ID '{id}' is already in use");
                var slot = data.DeepClone().AsObject();
                slot.Remove("parent");
                slot["id"] = id;
                slot["components"] = new JsonArray();
                slot["children"] = new JsonArray();
                foreach (var (_, member) in slot)
                    if (member is JsonObject field && field["id"] is { } memberId)
                        _memberIds.Add(memberId.GetValue<string>());
                _slots[id] = slot;
                ((JsonArray)parent["children"]!).Add(new JsonObject { ["link"] = id });
                return new JsonObject { ["$type"] = "newEntityId", ["success"] = true, ["entityId"] = id };
            }

            case "addComponent":
            {
                var slotId = operation["containerSlotId"]!.GetValue<string>();
                if (!_slots.TryGetValue(slotId, out var slot))
                    return Error($"Slot with ID '{slotId}' not found.");
                var componentType = data!["componentType"]!.GetValue<string>();
                if (componentType == RefusedComponentType)
                    return Error("Invalid component type. Error: Failed to resolve type");
                var id = data["id"]?.GetValue<string>() ?? $"Reso_{++_allocated:X}";
                var component = new JsonObject { ["id"] = id, ["componentType"] = componentType, ["members"] = AllMembers(componentType, id) };
                WriteMembers(component, data["members"]?.AsObject(), references);
                _components[id] = (component, slotId);
                ((JsonArray)slot["components"]!).Add(new JsonObject { ["link"] = id });
                return new JsonObject { ["$type"] = "newEntityId", ["success"] = true, ["entityId"] = id };
            }

            case "updateComponent":
            {
                var id = data!["id"]!.GetValue<string>();
                if (!_components.TryGetValue(id, out var entry))
                    return Error($"Component with ID '{id}' not found.");
                WriteMembers(entry.Component, data["members"]?.AsObject(), references);
                return new JsonObject { ["$type"] = "response", ["success"] = true };
            }

            case "getComponent":
            {
                var id = operation["componentId"]!.GetValue<string>();
                return _components.TryGetValue(id, out var entry)
                    ? new JsonObject { ["$type"] = "componentData", ["success"] = true, ["data"] = entry.Component.DeepClone() }
                    : Error($"Component with ID '{id}' not found.");
            }

            case "getSlot":
            {
                var id = operation["slotId"]!.GetValue<string>();
                return _slots.ContainsKey(id)
                    ? new JsonObject { ["$type"] = "slotData", ["success"] = true, ["data"] = Tree(id) }
                    : Error($"Slot with ID '{id}' not found.");
            }

            case "removeSlot":
            {
                var id = operation["slotId"]!.GetValue<string>();
                if (!_slots.ContainsKey(id))
                    return Error($"Slot with ID '{id}' not found.");
                Remove(id);
                foreach (var parent in _slots.Values)
                {
                    var children = (JsonArray)parent["children"]!;
                    foreach (var link in children.Where(child => child!["link"]!.GetValue<string>() == id).ToList())
                        children.Remove(link);
                }

                return new JsonObject { ["$type"] = "response", ["success"] = true };
            }

            default:
                return Error($"the fake host does not handle {operation["$type"]}");
        }
    }

    private CatalogComponent? Definition(string componentType)
    {
        var open = componentType.IndexOf('<');
        var encoded = open < 0 ? componentType : componentType[..open];
        return _catalog.Components.Values.FirstOrDefault(component => component.Encoded == encoded);
    }

    /// <summary>The engine answers getComponent with every member, including those a push left alone.</summary>
    private JsonObject AllMembers(string componentType, string componentId)
    {
        var members = new JsonObject();
        var open = componentType.IndexOf('<');
        var encoded = open < 0 ? componentType : componentType[..open];
        var definition = Definition(componentType);
        var node = _catalog.Nodes.Values.FirstOrDefault(node => node.Encoded == encoded);
        // a port is a member of its name, but a node read or fired whole ("*") has no member
        var nodeMembers = node is null ? [] : node.Inputs.Keys.Concat(node.References.Keys).Concat(node.Outputs.Keys).Concat(node.Operations)
            .Concat(node.ImpulseOutputs).Concat(node.Members.Keys).Where(name => name != "*");
        foreach (var name in (definition?.Members.Keys ?? []).Concat(nodeMembers))
        {
            var id = $"{componentId}.Fake_{++_allocated:X}";
            members[name] = new JsonObject { ["$type"] = "empty", ["id"] = id };
            _memberIds.Add(id);
        }

        return members;
    }

    private void WriteMembers(JsonObject component, JsonObject? written, List<string> references)
    {
        if (written is null)
            return;
        var members = component["members"]!.AsObject();
        foreach (var (name, value) in written)
        {
            var member = value!.DeepClone().AsObject();
            member["id"] ??= members[name]?["id"]?.DeepClone();
            if (member["id"] is { } memberId)
                _memberIds.Add(memberId.GetValue<string>());
            AddElementMembers(component["componentType"]!.GetValue<string>(), name, member);
            CollectTargets(member, references);
            members[name] = member;
        }
    }

    /// <summary>The engine makes every member of a list element with its own ID, whether the push wrote it or not.</summary>
    private void AddElementMembers(string componentType, string listName, JsonObject list)
    {
        if (list["elements"] is JsonArray fieldElements && Definition(componentType)?.Members.GetValueOrDefault(listName) is { Kind: MemberKind.List })
        {
            foreach (var fieldElement in fieldElements.OfType<JsonObject>())
            {
                fieldElement["id"] ??= $"Reso_{++_allocated:X}";
                _memberIds.Add(fieldElement["id"]!.GetValue<string>());
            }
        }

        if (list["elements"] is not JsonArray elements
            || Definition(componentType)?.Members.GetValueOrDefault(listName) is not { Kind: MemberKind.StructList, Value.Type: { } elementType }
            || _catalog.SyncObjectMembers(elementType) is not { } elementMembers)
            return;
        foreach (var element in elements.OfType<JsonObject>())
        {
            if (element["members"] is not JsonObject written)
                element["members"] = written = new JsonObject();
            foreach (var name in elementMembers.Keys)
            {
                if (written[name] is not JsonObject member)
                    written[name] = member = new JsonObject { ["$type"] = "empty" };
                member["id"] ??= $"Reso_{++_allocated:X}";
                _memberIds.Add(member["id"]!.GetValue<string>());
            }
        }
    }

    private static void CollectTargets(JsonNode node, List<string> references)
    {
        if (node is JsonObject reference && reference["$type"]?.GetValue<string>() == "reference" && reference["targetId"] is { } target)
            references.Add(target.GetValue<string>());
        if (node is JsonObject container)
            foreach (var (_, child) in container)
                if (child is not null)
                    CollectTargets(child, references);
        if (node is JsonArray items)
            foreach (var child in items)
                if (child is not null)
                    CollectTargets(child, references);
    }

    private JsonObject Tree(string slotId)
    {
        var slot = _slots[slotId].DeepClone().AsObject();
        slot["components"] = new JsonArray([.. ((JsonArray)_slots[slotId]["components"]!).Select(link => _components[link!["link"]!.GetValue<string>()].Component)
            .Where(component => component["componentType"]!.GetValue<string>() != UnreadComponentType).Select(component => (JsonNode)component.DeepClone())]);
        slot["children"] = new JsonArray([.. ((JsonArray)_slots[slotId]["children"]!).Select(link => (JsonNode)Tree(link!["link"]!.GetValue<string>()))]);
        return slot;
    }

    private void Remove(string slotId)
    {
        var slot = _slots[slotId];
        foreach (var link in (JsonArray)slot["children"]!)
            Remove(link!["link"]!.GetValue<string>());
        foreach (var link in (JsonArray)slot["components"]!)
            _components.Remove(link!["link"]!.GetValue<string>());
        _slots.Remove(slotId);
    }
}
