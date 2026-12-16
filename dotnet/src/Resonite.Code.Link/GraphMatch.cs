namespace Resonite.Code.Link;

/// <summary>Which node of a built graph is which node of the session's, and what has no partner.</summary>
public sealed record GraphMapping(IReadOnlyDictionary<string, string> WantedToLive, IReadOnlyList<string> UnmatchedWanted, IReadOnlyList<string> UnmatchedLive);

/// <summary>Pairs the nodes of a built graph with those of the session's, as far as the wires agree.</summary>
public static class GraphMatch
{
    private sealed record Neighbour(string Label, string Other);

    public static GraphMapping Match(GraphShape wanted, GraphShape live)
    {
        var wantedEdges = Edges(wanted);
        var liveEdges = Edges(live);
        var wantedNodes = wanted.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);
        var liveNodes = live.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            if (Propagate(wanted, live, wantedEdges, liveEdges, mapping, taken))
                continue;
            if (Seed(wanted, live, mapping, taken, sameContent: true))
                continue;
            if (Seed(wanted, live, mapping, taken, sameContent: false))
                continue;
            break;
        }

        return new GraphMapping(mapping, wanted.Nodes.Where(node => !mapping.ContainsKey(node.Key)).Select(node => node.Key).ToList(),
            live.Nodes.Where(node => !taken.Contains(node.Key)).Select(node => node.Key).ToList());
    }

    /// <summary>What still differs once the pairs are laid over each other.</summary>
    public static IReadOnlyList<string> Differences(GraphShape wanted, GraphShape live, GraphMapping mapping)
    {
        var differences = new List<string>();
        var wantedNodes = wanted.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);
        var liveNodes = live.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);
        foreach (var key in mapping.UnmatchedWanted)
            differences.Add($"wanted node {wantedNodes[key].Type} ({key}) has no partner in the session");
        foreach (var key in mapping.UnmatchedLive)
            differences.Add($"session node {liveNodes[key].Type} ({key}) has no partner in the text");

        var wantedEdges = Edges(wanted);
        var liveEdges = Edges(live);
        foreach (var (wantedKey, liveKey) in mapping.WantedToLive)
        {
            var wantedNode = wantedNodes[wantedKey];
            var liveNode = liveNodes[liveKey];
            if (wantedNode.Local != liveNode.Local)
                differences.Add($"{wantedNode.Type} ({wantedKey}): content {wantedNode.Local} against {liveNode.Local}");
            var expected = wantedEdges[wantedKey].Select(edge => edge.Label + "->" + (mapping.WantedToLive.GetValueOrDefault(edge.Other) ?? "?" + edge.Other)).Order(StringComparer.Ordinal).ToList();
            var actual = liveEdges[liveKey].Select(edge => edge.Label + "->" + edge.Other).Order(StringComparer.Ordinal).ToList();
            foreach (var missing in expected.Except(actual))
                differences.Add($"{wantedNode.Type} ({wantedKey}): wire {missing} is wanted and not in the session");
            foreach (var extra in actual.Except(expected))
                differences.Add($"{wantedNode.Type} ({wantedKey}): wire {extra} is in the session and not wanted");
        }

        return differences;
    }

    private static Dictionary<string, List<Neighbour>> Edges(GraphShape shape)
    {
        var edges = shape.Nodes.ToDictionary(node => node.Key, _ => new List<Neighbour>(), StringComparer.Ordinal);
        void Add(string at, string label, string other)
        {
            if (edges.TryGetValue(at, out var list))
                list.Add(new Neighbour(label, other));
        }

        foreach (var read in shape.Reads)
        {
            Add(read.Target, $"in|{read.Port}|{read.Output}", read.Source);
            Add(read.Source, $"out|{read.Port}|{read.Output}", read.Target);
        }

        foreach (var impulse in shape.Impulses)
        {
            Add(impulse.Source, $"fires|{impulse.Port}|{impulse.Operation}", impulse.Target);
            Add(impulse.Target, $"firedby|{impulse.Port}|{impulse.Operation}", impulse.Source);
        }

        foreach (var node in shape.Nodes.Where(node => node.DrivesCompanion is not null))
        {
            Add(node.Key, $"drives|{node.DrivesCompanion!.Value.Port}", node.DrivesCompanion.Value.Node);
            Add(node.DrivesCompanion.Value.Node, $"drivenby|{node.DrivesCompanion.Value.Port}", node.Key);
        }

        return edges;
    }

    /// <summary>Pairs every free node with the free node of its type whose wires agree most with the pairs so far.</summary>
    private static bool Propagate(GraphShape wanted, GraphShape live, Dictionary<string, List<Neighbour>> wantedEdges, Dictionary<string, List<Neighbour>> liveEdges,
        Dictionary<string, string> mapping, HashSet<string> taken)
    {
        var candidates = new List<(ShapeNode Wanted, ShapeNode Live, int Score, bool SameContent)>();
        foreach (var wantedNode in wanted.Nodes.Where(node => !mapping.ContainsKey(node.Key)))
        {
            foreach (var liveNode in live.Nodes.Where(node => !taken.Contains(node.Key) && GraphShape.NormalType(node.Type) == GraphShape.NormalType(wantedNode.Type)))
            {
                var liveSet = liveEdges[liveNode.Key].Select(edge => (edge.Label, edge.Other)).ToHashSet();
                var score = wantedEdges[wantedNode.Key].Count(edge => mapping.TryGetValue(edge.Other, out var partner) && liveSet.Contains((edge.Label, partner)));
                if (score > 0)
                    candidates.Add((wantedNode, liveNode, score, wantedNode.Local == liveNode.Local));
            }
        }

        var progressed = false;
        foreach (var candidate in candidates.OrderByDescending(entry => entry.Score).ThenByDescending(entry => entry.SameContent))
        {
            if (mapping.ContainsKey(candidate.Wanted.Key) || taken.Contains(candidate.Live.Key))
                continue;
            mapping[candidate.Wanted.Key] = candidate.Live.Key;
            taken.Add(candidate.Live.Key);
            progressed = true;
        }

        return progressed;
    }

    /// <summary>Pairs one free node with a free node of its type, so propagation has somewhere to start.</summary>
    private static bool Seed(GraphShape wanted, GraphShape live, Dictionary<string, string> mapping, HashSet<string> taken, bool sameContent)
    {
        var freeWanted = wanted.Nodes.Where(node => !mapping.ContainsKey(node.Key)).ToList();
        var freeLive = live.Nodes.Where(node => !taken.Contains(node.Key)).ToList();
        bool Alike(ShapeNode wantedNode, ShapeNode liveNode) =>
            GraphShape.NormalType(liveNode.Type) == GraphShape.NormalType(wantedNode.Type) && (!sameContent || liveNode.Local == wantedNode.Local);

        foreach (var unique in new[] { true, false })
        {
            foreach (var wantedNode in freeWanted)
            {
                var partners = freeLive.Where(node => Alike(wantedNode, node)).ToList();
                if (partners.Count == 0 || (unique && (partners.Count > 1 || freeWanted.Count(node => Alike(node, partners[0])) > 1)))
                    continue;
                mapping[wantedNode.Key] = partners[0].Key;
                taken.Add(partners[0].Key);
                return true;
            }
        }

        return false;
    }
}
