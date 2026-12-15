using ResoniteLink;

namespace Resonite.Code.Link;

public sealed record FoundSession(string Name, string Id, int Port);

/// <summary>Finds ResoniteLink sessions from the engine's UDP 12512 announcements, never by port scans.</summary>
public static class SessionFinder
{
    // Announcements come every 10 s, so a full interval and a second hears every running session.
    public static readonly TimeSpan DefaultWait = LinkSessionListener.ANNOUNCE_INTERVAL + TimeSpan.FromSeconds(1);

    // Returns before `wait` once a session matching `name` is heard and `settle` passes with no new one.
    public static async Task<IReadOnlyList<FoundSession>> Listen(TimeSpan wait, string? name, TimeSpan settle, CancellationToken cancellation)
    {
        using var listener = new LinkSessionListener();
        listener.Start();
        var deadline = DateTime.UtcNow + wait;
        var heard = new List<ResoniteLinkSession>();
        DateTime? settledAt = null;
        var lastCount = 0;
        while (DateTime.UtcNow < deadline && !cancellation.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellation).ConfigureAwait(false);
            heard.Clear();
            listener.GetDiscoveredSessions(heard);
            if (heard.Count != lastCount)
            {
                lastCount = heard.Count;
                settledAt = heard.Any(session => Matches(session, name)) ? DateTime.UtcNow + settle : null;
            }

            if (settledAt is { } settledTime && DateTime.UtcNow >= settledTime)
                break;
        }

        heard.Clear();
        listener.GetDiscoveredSessions(heard);
        return heard.Select(session => new FoundSession(session.SessionName, session.SessionId, session.LinkPort))
            .OrderBy(session => session.Name, StringComparer.Ordinal)
            .ToList();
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

    private static bool Matches(ResoniteLinkSession session, string? name) =>
        name is null || string.Equals(session.SessionName, name, StringComparison.OrdinalIgnoreCase);

    private static string Describe(IReadOnlyList<FoundSession> sessions) =>
        sessions.Count == 0 ? "none" : string.Join(", ", sessions.Select(session => $"'{session.Name}' (port {session.Port})"));
}
