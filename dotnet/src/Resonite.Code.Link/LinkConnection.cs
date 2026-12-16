using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Resonite.Code.Link;

/// <summary>One WebSocket to a session, where a lost connection fails every request waiting on it.</summary>
internal sealed class LinkConnection : IDisposable
{
    private const int ReceiveChunkBytes = 65536;
    private const int MaxJsonDepth = 4096;

    /// <summary>The engine writes a float that is not finite as a name, so both directions accept the names.</summary>
    public static readonly JsonSerializerOptions WireOptions = new()
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        MaxDepth = MaxJsonDepth,
    };

    private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = MaxJsonDepth };

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _pending = new(StringComparer.Ordinal);
    private LinkException? _failure;

    private LinkConnection()
    {
    }

    public static async Task<LinkConnection> Connect(int port, CancellationToken cancellation)
    {
        var connection = new LinkConnection();
        try
        {
            await connection._socket.ConnectAsync(new Uri($"ws://localhost:{port}/"), cancellation).ConfigureAwait(false);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        _ = Task.Run(connection.Receive);
        return connection;
    }

    /// <summary>Sends one message built by <paramref name="writeFields"/> and returns the response that names its message ID.</summary>
    public async Task<JsonObject> Request(string type, Action<Utf8JsonWriter>? writeFields, TimeSpan timeout)
    {
        ThrowIfLost();
        var messageId = Guid.NewGuid().ToString();
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[messageId] = answer;
        try
        {
            ThrowIfLost();
            await Send(Serialize(type, messageId, writeFields)).ConfigureAwait(false);
            return await answer.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new LinkException($"ResoniteLink did not answer within {timeout.TotalSeconds:0} s");
        }
        catch (Exception exception) when (exception is not LinkException && _failure is { } lost)
        {
            throw new LinkException(lost.Message, lost);
        }
        finally
        {
            _pending.TryRemove(messageId, out _);
        }
    }

    public static void WriteNode(Utf8JsonWriter writer, string name, JsonNode node)
    {
        writer.WritePropertyName(name);
        node.WriteTo(writer, WireOptions);
    }

    public void Dispose()
    {
        Fail(new LinkException("the ResoniteLink connection was closed by this client"));
        _socket.Dispose();
        _stop.Dispose();
        _sending.Dispose();
    }

    private void ThrowIfLost()
    {
        if (_failure is { } lost)
            throw new LinkException(lost.Message, lost);
    }

    private static byte[] Serialize(string type, string messageId, Action<Utf8JsonWriter>? writeFields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("$type", type);
            writer.WriteString("messageId", messageId);
            writeFields?.Invoke(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private async Task Send(byte[] message)
    {
        await _sending.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(message, WebSocketMessageType.Text, true, _stop.Token).ConfigureAwait(false);
        }
        finally
        {
            _sending.Release();
        }
    }

    private async Task Receive()
    {
        var chunk = new byte[ReceiveChunkBytes];
        var message = new ArrayBufferWriter<byte>();
        try
        {
            while (true)
            {
                message.Clear();
                ValueWebSocketReceiveResult received;
                do
                {
                    received = await _socket.ReceiveAsync(chunk.AsMemory(), _stop.Token).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        Fail(new LinkException("the session closed the ResoniteLink connection"));
                        return;
                    }

                    message.Write(chunk.AsSpan(0, received.Count));
                }
                while (!received.EndOfMessage);

                if (received.MessageType == WebSocketMessageType.Binary)
                {
                    Fail(new LinkException("the session sent a binary message, which this client does not read"));
                    return;
                }

                Deliver(message.WrittenSpan);
            }
        }
        catch (Exception exception)
        {
            Fail(new LinkException($"the ResoniteLink connection was lost: {exception.Message}", exception));
        }
    }

    private void Deliver(ReadOnlySpan<byte> utf8)
    {
        var response = (JsonObject)JsonNode.Parse(utf8, null, ParseOptions)!;
        if (response["sourceMessageId"]?.GetValue<string>() is { } id && _pending.TryRemove(id, out var answer))
            answer.TrySetResult(response);
    }

    private void Fail(LinkException failure)
    {
        if (Interlocked.CompareExchange(ref _failure, failure, null) is not null)
            return;
        foreach (var answer in _pending.Values)
            answer.TrySetException(failure);
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _socket.Abort();
    }
}
