namespace Resonite.Code.Layout;

/// <summary>
/// The "split" input setting: a node read whole by several ports is copied once per further reader, so each copy stands
/// beside its reader and no wire fans out across the graph. Two kinds are copied:
///
///   - a pure input that reads nothing (the ValueInput, ValueObjectInput, ElementSource, RefObjectInput, GlobalValue,
///     DynamicVariableValueInput, DynamicVariableObjectInput, ValueSource, ObjectSource and ReferenceSource families)
///   - a computed node the caller names (a value or object function node that is not a Random) whose whole input tree
///     is made of these two kinds and holds at most 8 nodes; it gets a copy of every wire into it, so its tree is
///     repeated per reader down to the leaves
///
/// The engine evaluates a function node once per evaluation and keeps its value, so a copy gives the same value for one
/// more evaluation. Any other node keeps its identity: a store a write targets, a node read through one of several
/// outputs, anything in an impulse chain, and any node a drive names.
///
/// A copy has the id `&lt;id&gt; copy &lt;n&gt;`, the original's name (or its id when it has none), panel and payload, and stands
/// right after the original. Ported from our internal EX0Link mod.
/// </summary>
public static class SourceCopies
{
    private const string CopyMark = " copy ";
    private const string WholeOutput = "*";
    // past this many nodes a fanned wire costs less than the repeated tree
    private const int MaxCopiedTree = 8;
    // every pass leaves a source with one reader, so the passes end; this only stops a defect
    private const int MaxPasses = 100_000;

    private static readonly string[] PureInputFamilies =
    [
        "ValueInput", "ValueObjectInput", "ElementSource", "RefObjectInput", "GlobalValue", "DynamicVariableValueInput",
        "DynamicVariableObjectInput", "ValueSource", "ObjectSource", "ReferenceSource",
    ];

    public static bool IsPureInput(FluxNode node)
    {
        string shortType = FluxGraph.ShortType(node.Type);
        return PureInputFamilies.Any(family => shortType.StartsWith(family, StringComparison.Ordinal));
    }

    /// <summary>The graph with its shared sources split, and the number of copies each original got.
    /// isComputedNode says whether a copy of a node that reads computes the same value as the original.</summary>
    public static (FluxGraph Graph, Dictionary<string, int> Copies) Split(FluxGraph graph, Func<FluxNode, bool>? isComputedNode = null)
    {
        var split = graph.Clone();
        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        var originOf = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int pass = 0; pass < MaxPasses; pass++)
            if (!CopyOneSource(split, isComputedNode, copies, originOf))
                break;
        return (split, copies);
    }

    private static bool CopyOneSource(FluxGraph graph, Func<FluxNode, bool>? isComputedNode, Dictionary<string, int> copies, Dictionary<string, string> originOf)
    {
        var nodeById = graph.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var reading = new HashSet<string>(StringComparer.Ordinal);
        var inChain = new HashSet<string>(StringComparer.Ordinal);
        var partlyRead = new HashSet<string>(StringComparer.Ordinal);
        var readIndicesOf = new Dictionary<string, List<int>>(StringComparer.Ordinal);   // source to the indices of the wires reading it
        // indices, not wires: a wire repointed at a copy earlier in this pass is repeated as it now stands
        var wiresInto = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var sourcesOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (int index = 0; index < graph.Reads.Count; index++)
        {
            var wire = graph.Reads[index];
            reading.Add(wire.Target);
            ListOf(wiresInto, wire.Target).Add(index);
            if (!sourcesOf.TryGetValue(wire.Target, out var upstream))
                sourcesOf[wire.Target] = upstream = new HashSet<string>(StringComparer.Ordinal);
            upstream.Add(wire.Source);
            ListOf(readIndicesOf, wire.Source).Add(index);
            if (wire.SourceOutput is not null && wire.SourceOutput != WholeOutput)
                partlyRead.Add(wire.Source);
        }
        foreach (var impulse in graph.Impulses)
        {
            inChain.Add(impulse.Source);
            inChain.Add(impulse.Target);
        }

        bool Movable(string id) => !inChain.Contains(id) && !graph.Driven.Contains(id) && !partlyRead.Contains(id);
        bool IsComputed(FluxNode node) => isComputedNode is not null && isComputedNode(node);

        // the nodes of id's input tree, id included, or null when one of them cannot be repeated or the tree is too big
        HashSet<string>? CopyableTree(string id)
        {
            var tree = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(id);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!tree.Add(current))
                    continue;
                if (tree.Count > MaxCopiedTree || !nodeById.TryGetValue(current, out var node) || !Movable(current))
                    return null;
                bool readsSomething = reading.Contains(current);
                if (readsSomething ? !IsComputed(node) : !(IsPureInput(node) || IsComputed(node)))
                    return null;
                foreach (var upstream in sourcesOf.GetValueOrDefault(current) ?? [])
                    pending.Push(upstream);
            }
            return tree;
        }

        // A copied source that reads nothing adds no reader to any node, so every node after it is judged as the next
        // pass would judge it and the pass goes on; a copied computed node adds readers, so a new pass starts.
        bool copiedAny = false;
        foreach (var original in graph.Nodes.ToList())
        {
            string source = original.Id;
            if (!readIndicesOf.TryGetValue(source, out var ends) || ends.Count < 2 || CopyableTree(source) is null)
                continue;
            int position = graph.Nodes.IndexOf(original);
            // a copy read twice is numbered from the original: `me copy 4`, not `me copy 2 copy 1`
            string origin = originOf.GetValueOrDefault(source) ?? source;
            int copyNumber = copies.GetValueOrDefault(origin);
            for (int reader = 1; reader < ends.Count; reader++)
            {
                string copyId;
                do
                    copyId = $"{origin}{CopyMark}{++copyNumber}";
                while (nodeById.ContainsKey(copyId));
                originOf[copyId] = origin;
                var copied = original with { Id = copyId, Name = original.Name ?? origin };
                graph.Nodes.Insert(++position, copied);
                nodeById[copyId] = copied;
                graph.Reads[ends[reader]] = graph.Reads[ends[reader]] with { Source = copyId };
                foreach (int wireIndex in wiresInto.GetValueOrDefault(source) ?? [])
                    graph.Reads.Add(graph.Reads[wireIndex] with { Target = copyId });
            }
            copies[origin] = copyNumber;
            if (reading.Contains(source))
                return true;
            copiedAny = true;
        }
        return copiedAny;
    }

    private static List<T> ListOf<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        return list;
    }
}
