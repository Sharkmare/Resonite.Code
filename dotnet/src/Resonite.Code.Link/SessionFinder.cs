using ResoniteLink;

namespace Resonite.Code.Link;

public sealed record FoundSession(string Name, string Id, int Port);

// Finds ResoniteLink sessions the way the official Unity SDK does: it listens, it does not scan ports. The engine's
// LAN announcer broadcasts {sessionName, sessionID, linkPort} to UDP 12512 every 10 seconds for each session with
// ResoniteLink on; LinkSessionListener (the ResoniteLink package's own) collects them.
public static class SessionFinder
{
    // Announcements come every 10 s, so a full interval and a little more hears every running session once.
    public static readonly TimeSpan DefaultWait = LinkSessionListener.ANNOUNCE_INTERVAL + TimeSpan.FromSeconds(1);

    // Waits up to `wait`, returning early once a session matching `name` (or any session, when name is null) is heard
    // and `settle` passes without a new one.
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

    // One session connects alone; several need a name. Null with a reason when no choice can be made.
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
