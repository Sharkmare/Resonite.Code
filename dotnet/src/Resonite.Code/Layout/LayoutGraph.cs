namespace Resonite.Code.Layout;

/// <summary>A position in metres in the space of the graph's group slot: x to the right, y upwards with the first band
/// at 0, z away from the reader. A node's position is the centre of its panel.</summary>
public readonly record struct NodePosition(double X, double Y, double Z);

/// <summary>A node panel's size in metres.</summary>
public readonly record struct PanelSize(double Width, double Height);

/// <summary>A graph indexed for the column layout: who reads whom in port order, who fires whom, and how big each panel
/// is. Relays already on a wire are not nodes of the columns: they are listed with the two ends of the wire they carry.</summary>
public sealed class LayoutGraph
{
    private readonly List<string> _order = [];
    private readonly Dictionary<string, PanelSize> _sizes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _readers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _fires = new(StringComparer.Ordinal);
    private readonly HashSet<string> _fired = new(StringComparer.Ordinal);
    private readonly List<(string Source, string Target)> _wires = [];
    private readonly Dictionary<string, (string Source, string Target)> _relayEnds = new(StringComparer.Ordinal);

    /// <summary>The nodes in the order they were added, which is the order statements and stacks are placed in.</summary>
    public IReadOnlyList<string> Order => _order;

    /// <summary>(source, target) of every wire, data and impulse, with relays joined out.</summary>
    public IReadOnlyList<(string Source, string Target)> Wires => _wires;

    /// <summary>Relay node to the two ends of the wire it carries.</summary>
    public IReadOnlyDictionary<string, (string Source, string Target)> RelayEnds => _relayEnds;

    public IReadOnlySet<string> Fired => _fired;

    public void AddNode(string id, PanelSize size)
    {
        _order.Add(id);
        _sizes[id] = size;
    }

    public void AddRelay(string id, PanelSize size, string source, string target)
    {
        _sizes[id] = size;
        _relayEnds[id] = (source, target);
    }

    public PanelSize SizeOf(string id) => _sizes[id];

    public double Width(string id) => _sizes[id].Width;

    public double Height(string id) => _sizes[id].Height;

    /// <summary>A data wire into target. Add a target's reads in its port order: its inputs stack in that order.</summary>
    public void AddRead(string target, string source)
    {
        var sources = ListOf(_sources, target);
        if (!sources.Contains(source))
            sources.Add(source);
        ListOf(_readers, source).Add(target);
        _wires.Add((source, target));
    }

    /// <summary>An impulse wire. Add a node's impulses in its output order.</summary>
    public void AddFire(string source, string target)
    {
        ListOf(_fires, source).Add(target);
        _fired.Add(target);
        _wires.Add((source, target));
    }

    /// <summary>An action: a node at either end of an impulse wire.</summary>
    public bool InChain(string id) => _fires.ContainsKey(id) || _fired.Contains(id);

    public IReadOnlyList<string> SourcesOf(string id) => _sources.TryGetValue(id, out var list) ? list : [];

    public IReadOnlyList<string> ReadersOf(string id) => _readers.TryGetValue(id, out var list) ? list : [];

    public IReadOnlyList<string> FiresOf(string id) => _fires.TryGetValue(id, out var list) ? list : [];

    private static List<string> ListOf(Dictionary<string, List<string>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        return list;
    }
}
