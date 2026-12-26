using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Resonite.Code.Link;

public sealed record FoundSession(string Name, string Id, int Port);

/// <summary>Finds ResoniteLink sessions from the engine's UDP announcements, never by port scans.</summary>
public static class SessionFinder
{
    /// <summary>Every session with ResoniteLink on sends a datagram to this port on the local network.</summary>
    public const int AnnouncePort = 12512;

    public static readonly TimeSpan AnnounceInterval = TimeSpan.FromSeconds(10);

    // Announcements come every 10 s, so a full interval and a second hears every running session.
    public static readonly TimeSpan DefaultWait = AnnounceInterval + TimeSpan.FromSeconds(1);

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    // Returns before `wait` once a session matching `name` is heard and `settle` passes with no new one.
    public static async Task<IReadOnlyList<FoundSession>> Listen(TimeSpan wait, string? name, TimeSpan settle, CancellationToken cancellation, IPAddress? address = null)
    {
        using var listener = new UdpClient();
        listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Client.Bind(new IPEndPoint(address ?? IPAddress.Any, AnnouncePort));
        var deadline = DateTime.UtcNow + wait;
        var heard = new Dictionary<string, FoundSession>(StringComparer.Ordinal);
        DateTime? settledAt = null;
        var lastCount = 0;
        while (DateTime.UtcNow < deadline && !cancellation.IsCancellationRequested)
        {
            using var tick = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            tick.CancelAfter(Tick);
            try
            {
                Record(heard, (await listener.ReceiveAsync(tick.Token).ConfigureAwait(false)).Buffer);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
            }

            if (heard.Count != lastCount)
            {
                lastCount = heard.Count;
                settledAt = heard.Values.Any(session => Matches(session, name)) ? DateTime.UtcNow + settle : null;
            }

            if (settledAt is { } settledTime && DateTime.UtcNow >= settledTime)
                break;
        }

        return heard.Values.OrderBy(session => session.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>A negative port means the session closed, and anything unreadable is ignored.</summary>
    private static void Record(Dictionary<string, FoundSession> heard, byte[] datagram)
    {
        try
        {
            var announcement = JsonNode.Parse(datagram)!.AsObject();
            var id = announcement["sessionID"]?.GetValue<string>();
            if (string.IsNullOrEmpty(id))
                return;
            var port = announcement["linkPort"]?.GetValue<int>() ?? -1;
            if (port < 0)
                heard.Remove(id);
            else
                heard[id] = new FoundSession(announcement["sessionName"]?.GetValue<string>() ?? "", id, port);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
        }
    }

    // Null with a reason when no session, or several without a name, leaves no choice.
    public static (FoundSession? Session, string? Problem) Choose(IReadOnlyList<FoundSession> sessions, string? name)
    {
        if (name is not null)
        {
            var named = sessions.Where(session => string.Equals(session.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            return named.Count switch
            {
                1 => (named[0], null),
                0 => (null, $"no ResoniteLink session is named '{name}'; heard: {Describe(sessions)}"),
                _ => (null, $"{named.Count} ResoniteLink sessions are named '{name}'; give --port to pick one"),
            };
        }

        return sessions.Count switch
        {
            1 => (sessions[0], null),
            0 => (null, "no ResoniteLink session announced itself; turn ResoniteLink on in a world (Session settings), or give --port"),
            _ => (null, $"{sessions.Count} ResoniteLink sessions are running; give --session NAME: {Describe(sessions)}"),
        };
    }

    private static bool Matches(FoundSession session, string? name) =>
        name is null || string.Equals(session.Name, name, StringComparison.OrdinalIgnoreCase);

    private static string Describe(IReadOnlyList<FoundSession> sessions) =>
        sessions.Count == 0 ? "none" : string.Join(", ", sessions.Select(session => $"'{session.Name}' (port {session.Port})"));
}
