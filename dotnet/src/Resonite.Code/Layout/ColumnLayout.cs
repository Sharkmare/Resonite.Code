namespace Resonite.Code.Layout;

/// <summary>
/// Where each node of a ProtoFlux graph goes, so a person in the world can follow it. Resonite draws a wire straight and
/// routes it around nothing, so the layout keeps wires out of panels:
///
///   - a statement is a band, and the bands follow each other downwards
///   - the node an impulse fires stands one column right of the node that fires it
///   - entry statements that fire only one node stand stacked one column left of it, placed just before it
///   - what a node reads stands one column left, stacked in port order, and leftwards again for what that reads
///   - a node read from several places stands beside the first of its readers, like an input it owns, but behind the
///     plane (z +0.12)
///   - a node reading the output of an action that is not its neighbour is pulled in front (z -0.12); when two or
///     more read one action, the action goes behind the plane instead
///   - a graph whose single strip is taller than wide is wrapped into blocks of columns side by side, a roughly
///     square page; an input stack grown past a page goes on in a new group of columns to its left
///   - a relay stands in front of the plane, halfway along the wire it carries
///
/// A column is as wide as its widest node and every node stands flush with its right edge. A narrower node's left edge
/// is recessed, so a steep wire into it can cross a wider node of its column: the end of such a wire that is no action
/// is pulled in front of the plane, and when both ends are actions, every node it crosses that is no action is.
///
/// Ported from our internal EX0Link mod.
/// </summary>
public static class ColumnLayout
{
    public const double ColumnGap = 0.15;
    public const double StackGap = 0.03;
    public const double BandGap = 0.075;
    public const double BehindPlane = 0.12;
    public const double FrontOfPlane = -0.12;
    public const double BlockGap = 0.45;
    public const double EdgeMargin = 0.002;
    public const double RelaySpread = 0.05;
    // distant readers of one action's value that send the action behind the plane
    private const int FannedReaders = 2;
    private const int PositionDecimals = 4;
    // a strip between 1:1 and 2:1 still reads as a column, so a graph wraps once it is taller than wide
    private const double WrapWhenTallerBy = 1.0;
    // The automatic page assumes every block is as wide as the strip; a wrapped input stack adds only its own columns,
    // so smaller pages are tried, each this much smaller, and the squarest result is kept.
    private const double SmallerPageStep = 0.8;
    private const int SmallerPageTries = 8;

    /// <summary>A finished graph is a tower when it is at least this tall (metres) and this many times taller than wide.</summary>
    public const double TowerMinimumHeight = 3.0;
    public const double TowerWhenTallerBy = 2.5;

    public static bool IsTower(double width, double height) => height >= TowerMinimumHeight && height > width * TowerWhenTallerBy;

    /// <summary>Positions by node id, relays included, and the number of side-by-side blocks the graph was cut into.
    /// wrapHeight is metres of bands before a new block: 0 never wraps, null picks a roughly square page.</summary>
    public static (Dictionary<string, NodePosition> Positions, int Blocks) LayOut(LayoutGraph graph, double? wrapHeight)
    {
        var placement = Place(graph, 0);
        double wrap = wrapHeight ?? AutomaticWrap(graph, placement);
        if (wrap > 0 && placement.Bottom > wrap)
        {
            placement = Place(graph, wrap);
            if (wrapHeight is null)
                placement = Squarer(graph, placement, wrap);
        }
        int blocks = placement.Placed.Count == 0 ? 0 : placement.Placed.Values.Select(place => place.Block).Distinct().Count();
        return (Positions(graph, placement), blocks);
    }

    private sealed class Placement
    {
        public readonly Dictionary<string, (int Block, int Column, double Top, double Z)> Placed = new(StringComparer.Ordinal);
        public double Bottom;
    }

    private static double AutomaticWrap(LayoutGraph graph, Placement single)
    {
        if (single.Placed.Count == 0)
            return 0;
        var blocks = ColumnEdges(graph, single).Values;
        double width = blocks.Max(block => block.Right) - blocks.Min(block => block.Left);
        if (single.Bottom <= width * WrapWhenTallerBy)
            return 0;
        // k blocks of the strip's width and height/k each are about square when k = sqrt(height / width)
        return Math.Sqrt(single.Bottom * (width + BlockGap));
    }

    private static (double Width, double Height) ShapeOf(LayoutGraph graph, Placement placement)
    {
        var blocks = ColumnEdges(graph, placement).Values;
        return (blocks.Max(block => block.Right) - blocks.Min(block => block.Left), placement.Bottom);
    }

    private static double Squareness((double Width, double Height) shape) => Math.Max(shape.Height / shape.Width, shape.Width / shape.Height);

    private static Placement Squarer(LayoutGraph graph, Placement wrapped, double wrap)
    {
        var best = wrapped;
        var bestShape = ShapeOf(graph, wrapped);
        double page = wrap;
        for (int attempt = 0; attempt < SmallerPageTries && bestShape.Height > bestShape.Width * WrapWhenTallerBy; attempt++)
        {
            page *= SmallerPageStep;
            var candidate = Place(graph, page);
            var shape = ShapeOf(graph, candidate);
            if (Squareness(shape) < Squareness(bestShape))
                (best, bestShape) = (candidate, shape);
        }
        return best;
    }

    private static Placement Place(LayoutGraph graph, double wrap)
    {
        var result = new Placement();
        var placed = result.Placed;
        var owner = new Dictionary<string, string>(StringComparer.Ordinal);
        var shared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in graph.Order)
        {
            if (graph.InChain(id))
                continue;
            var readers = graph.ReadersOf(id);
            if (readers.Count == 1 && readers[0] != id)
                owner[id] = readers[0];
            else if (readers.Count > 1)
                shared.Add(id);
        }
        int block = 0;
        int leftmost = 0;   // the leftmost column the tree being placed reaches
        double nextTop = 0, deepest = 0;

        // With a wrap height, an input stack grown past it goes on in a new group of columns left of everything the
        // group before reaches, starting half its first row lower, so its wires run through the gaps between the rows.
        double PlaceTree(string id, int column, double top, double depth)
        {
            placed[id] = (block, column, top, depth);
            leftmost = Math.Min(leftmost, column);
            double bottom = top + graph.Height(id), childTop = top;
            int childColumn = column - 1, groupLeft = column;
            double? groupFirstHeight = null;
            foreach (var source in graph.SourcesOf(id))
            {
                if (placed.ContainsKey(source))
                    continue;
                double sourceDepth;
                if (owner.TryGetValue(source, out var sourceOwner) && sourceOwner == id)
                    sourceDepth = depth;
                else if (shared.Contains(source))
                    sourceDepth = BehindPlane;
                else
                    continue;
                if (wrap > 0 && groupFirstHeight.HasValue && childTop - top > wrap)
                {
                    childColumn = groupLeft - 1;
                    childTop = top + (groupFirstHeight.Value + StackGap) / 2;
                    groupLeft = childColumn + 1;
                    groupFirstHeight = null;
                }
                groupFirstHeight ??= graph.Height(source);
                int outerLeftmost = leftmost;
                leftmost = childColumn;
                double childBottom = PlaceTree(source, childColumn, childTop, sourceDepth);
                groupLeft = Math.Min(groupLeft, leftmost);
                leftmost = Math.Min(outerLeftmost, leftmost);
                bottom = Math.Max(bottom, childBottom);
                childTop = childBottom + StackGap;
            }
            return bottom;
        }

        var blockBottoms = new Dictionary<int, double>();   // block to where its next band starts
        // node to the entry statements (fired by nothing) that fire it and nothing else, in order
        var entryFirers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var id in graph.Order)
        {
            var targets = graph.FiresOf(id);
            if (!graph.InChain(id) || graph.Fired.Contains(id) || targets.Count == 0 || targets.Any(target => target != targets[0]))
                continue;
            if (!entryFirers.TryGetValue(targets[0], out var firers))
                entryFirers[targets[0]] = firers = [];
            firers.Add(id);
        }

        void Band(string id, int column, double depth = 0)
        {
            nextTop = PlaceTree(id, column, nextTop, depth) + BandGap;
            blockBottoms[block] = nextTop;
            deepest = Math.Max(deepest, nextTop);
        }

        void StartUnit()
        {
            if (wrap > 0 && nextTop > wrap)
            {
                block++;
                nextTop = 0;
            }
        }

        // The earlier block holding everything the node fires: the node belongs beside it, not in a block of its own to
        // the right, from which its impulses would run leftwards.
        int? EarlierHome(string id)
        {
            var targets = graph.FiresOf(id);
            if (wrap <= 0 || targets.Count == 0 || targets.Any(target => !placed.ContainsKey(target)))
                return null;
            var homes = targets.Select(target => placed[target].Block).Distinct().ToList();
            int home = homes.Min();
            return homes.Count == 1 && home != block ? home : null;
        }

        void BandAtHome(string id, int column, int home)
        {
            int currentBlock = block;
            block = home;
            int targetColumn = graph.FiresOf(id).Min(target => placed[target].Column) - 1;
            blockBottoms[home] = PlaceTree(id, Math.Min(column, targetColumn), blockBottoms[home], 0) + BandGap;
            deepest = Math.Max(deepest, blockBottoms[home]);
            block = currentBlock;
        }

        void Chain(string start, int column)
        {
            var pending = new List<(string Id, int Column)> { (start, column) };
            while (pending.Count > 0)
            {
                var (current, currentColumn) = pending[^1];
                pending.RemoveAt(pending.Count - 1);
                if (placed.ContainsKey(current))
                    continue;
                entryFirers.TryGetValue(current, out var firersOfCurrent);
                if (EarlierHome(current) is int home)
                {
                    BandAtHome(current, currentColumn, home);
                    foreach (var firer in firersOfCurrent ?? [])
                        if (!placed.ContainsKey(firer))
                            BandAtHome(firer, currentColumn - 1, home);
                    continue;
                }
                foreach (var firer in firersOfCurrent ?? [])
                    if (!placed.ContainsKey(firer))
                    {
                        StartUnit();
                        Band(firer, currentColumn - 1);
                    }
                StartUnit();   // a graph that is one statement still wraps: a block may break between two bands of a chain
                Band(current, currentColumn);
                var fires = graph.FiresOf(current);
                for (int index = fires.Count - 1; index >= 0; index--)
                    pending.Add((fires[index], currentColumn + 1));
            }
        }

        foreach (var id in graph.Order)
            if (graph.InChain(id) && !graph.Fired.Contains(id) && !placed.ContainsKey(id))
            {
                StartUnit();
                Chain(id, 0);
            }
        // an impulse loop nothing outside it enters, then what nothing fires or reads (drives, displays)
        foreach (var id in graph.Order)
            if (!placed.ContainsKey(id) && graph.InChain(id))
            {
                StartUnit();
                Chain(id, 0);
            }
        // a shared source waits for a reader to place it beside itself
        foreach (var id in graph.Order)
            if (!placed.ContainsKey(id) && !owner.ContainsKey(id) && !shared.Contains(id))
            {
                StartUnit();
                Band(id, 0);
            }
        foreach (var id in graph.Order)
            if (!placed.ContainsKey(id))
            {
                StartUnit();
                Band(id, 0, shared.Contains(id) ? BehindPlane : 0);
            }

        // A node reading an action that stands elsewhere is pulled in front of the plane. Two or more such readers of
        // one action send the action behind the plane instead and stay in it, so the fan runs behind the rest.
        var distantReaders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var fanOrder = new List<string>();
        foreach (var (source, target) in graph.Wires)
        {
            var at = placed[target];
            var from = placed[source];
            bool readsADistantAction = graph.InChain(source) && (at.Block != from.Block || at.Column != from.Column + 1);
            if (!readsADistantAction || graph.InChain(target) || at.Z != 0)
                continue;
            if (!distantReaders.TryGetValue(source, out var readers))
            {
                distantReaders[source] = readers = new HashSet<string>(StringComparer.Ordinal);
                fanOrder.Add(source);
            }
            readers.Add(target);
        }
        foreach (var source in fanOrder)
        {
            if (distantReaders[source].Count >= FannedReaders)
            {
                var from = placed[source];
                placed[source] = (from.Block, from.Column, from.Top, BehindPlane);
            }
            else
                foreach (var reader in distantReaders[source])
                {
                    var at = placed[reader];
                    placed[reader] = (at.Block, at.Column, at.Top, FrontOfPlane);
                }
        }
        result.Bottom = deepest;
        return result;
    }

    /// <summary>Per block: the left edge and width of each column, and the block's left and right edge. Column 0 of block
    /// 0 starts at x = 0, and each later block starts BlockGap right of the one before.</summary>
    private static Dictionary<int, (Dictionary<int, (double Left, double Width)> Columns, double Left, double Right)> ColumnEdges(
        LayoutGraph graph, Placement placement)
    {
        var edges = new Dictionary<int, (Dictionary<int, (double Left, double Width)>, double, double)>();
        double previousRight = double.NegativeInfinity;
        foreach (var block in placement.Placed.GroupBy(place => place.Value.Block).OrderBy(group => group.Key))
        {
            var widest = new Dictionary<int, double>();
            foreach (var (id, at) in block)
                widest[at.Column] = Math.Max(widest.GetValueOrDefault(at.Column), graph.Width(id));
            int minColumn = widest.Keys.Min(), maxColumn = widest.Keys.Max();
            var columns = new Dictionary<int, (double Left, double Width)>();
            double cursor = 0;
            for (int column = minColumn; column <= maxColumn; column++)
            {
                double width = widest.GetValueOrDefault(column);
                columns[column] = (cursor, width);
                cursor += width + ColumnGap;
            }
            double blockWidth = cursor - ColumnGap;
            double shift = block.Key == 0 && columns.ContainsKey(0) ? -columns[0].Left : previousRight + BlockGap;
            if (block.Key == 0 && !columns.ContainsKey(0))
                shift = 0;
            foreach (var column in columns.Keys.ToList())
                columns[column] = (columns[column].Left + shift, columns[column].Width);
            edges[block.Key] = (columns, shift, shift + blockWidth);
            previousRight = shift + blockWidth;
        }
        return edges;
    }

    private static Dictionary<string, NodePosition> Positions(LayoutGraph graph, Placement placement)
    {
        var edges = ColumnEdges(graph, placement);
        var positions = new Dictionary<string, NodePosition>(StringComparer.Ordinal);
        foreach (var id in graph.Order)
        {
            if (!placement.Placed.TryGetValue(id, out var at))
                continue;
            var (left, width) = edges[at.Block].Columns[at.Column];
            // flush with the column's right edge, so every output leaves from the column edge into the gap
            positions[id] = new NodePosition(Round(left + width - graph.Width(id) / 2), Round(-(at.Top + graph.Height(id) / 2)), at.Z);
        }
        foreach (var (source, target, inPlane, blockers) in Crossings(graph.Wires, positions, graph.SizeOf, everyBlocker: true))
        {
            if (!inPlane || positions[source].Z != 0 || positions[target].Z != 0)
                continue;
            if (!graph.InChain(target))
                positions[target] = positions[target] with { Z = FrontOfPlane };
            else if (!graph.InChain(source))
                positions[source] = positions[source] with { Z = FrontOfPlane };
            else
                foreach (var blocker in blockers)
                    if (!graph.InChain(blocker))
                        positions[blocker] = positions[blocker] with { Z = FrontOfPlane };
        }
        var taken = new HashSet<NodePosition>(positions.Values);
        foreach (var relay in graph.RelayEnds.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var (source, target) = graph.RelayEnds[relay];
            if (!positions.TryGetValue(source, out var from) || !positions.TryGetValue(target, out var to))
                continue;
            // halfway between the source's right edge and the target's left edge, where the wire runs
            double startX = from.X + graph.Width(source) / 2, endX = to.X - graph.Width(target) / 2;
            var place = new NodePosition(Round((startX + endX) / 2), Round((from.Y + to.Y) / 2), FrontOfPlane);
            while (taken.Contains(place))
                place = place with { Y = Round(place.Y - RelaySpread) };
            taken.Add(place);
            positions[relay] = place;
        }
        return positions;
    }

    private static double Round(double value) => Math.Round(value, PositionDecimals, MidpointRounding.ToEven);

    /// <summary>True when the segment from start to end passes through the rectangle (left, bottom, right, top).</summary>
    public static bool CrossesBox((double X, double Y) start, (double X, double Y) end, (double Left, double Bottom, double Right, double Top) box)
    {
        double entering = 0, leaving = 1;
        return Clip(start.X, end.X - start.X, box.Left, box.Right, ref entering, ref leaving)
               && Clip(start.Y, end.Y - start.Y, box.Bottom, box.Top, ref entering, ref leaving)
               && entering < leaving;
    }

    // one axis of the slab test: narrows [entering, leaving] to where the segment is inside (low, high)
    private static bool Clip(double origin, double delta, double low, double high, ref double entering, ref double leaving)
    {
        if (delta == 0)
            return low < origin && origin < high;
        double near = (low - origin) / delta, far = (high - origin) / delta;
        if (near > far)
            (near, far) = (far, near);
        entering = Math.Max(entering, near);
        leaving = Math.Min(leaving, far);
        return true;
    }

    /// <summary>(source, target, in plane) of every drawn wire that passes through the panel of a third node standing in
    /// the reading plane, drawn straight from the right edge of its source to the left edge of its target. In plane is
    /// false when an end stands behind or in front.</summary>
    public static List<(string Source, string Target, bool InPlane)> HittingWires(
        IEnumerable<(string Source, string Target)> wires, IReadOnlyDictionary<string, NodePosition> positions, Func<string, PanelSize> sizeOf) =>
        Crossings(wires, positions, sizeOf, everyBlocker: false).Select(hit => (hit.Source, hit.Target, hit.InPlane)).ToList();

    private static List<(string Source, string Target, bool InPlane, List<string> Blockers)> Crossings(
        IEnumerable<(string Source, string Target)> wires, IReadOnlyDictionary<string, NodePosition> positions,
        Func<string, PanelSize> sizeOf, bool everyBlocker)
    {
        // Panels grouped by their centre x (a column) and sorted down each column by their top: a wire meets only the
        // columns whose x range, widened by the widest panel, overlaps its own, and in each only the panels whose height
        // range overlaps its own. Panels of one column do not overlap, so their bottoms run in the same order.
        var boxes = positions.Where(entry => entry.Value.Z == 0).Select(entry => (Id: entry.Key, Box: BoxOf(entry.Value, sizeOf(entry.Key), EdgeMargin))).ToList();
        double widest = boxes.Count == 0 ? 0 : boxes.Max(entry => entry.Box.Right - entry.Box.Left);
        var columns = boxes
            .GroupBy(entry => (entry.Box.Left + entry.Box.Right) / 2)
            .OrderBy(column => column.Key)
            .Select(column => column.OrderByDescending(entry => entry.Box.Top).ToArray())
            .ToArray();
        var centres = columns.Select(column => (column[0].Box.Left + column[0].Box.Right) / 2).ToArray();
        var hitting = new List<(string, string, bool, List<string>)>();
        foreach (var (source, target) in wires)
        {
            if (!positions.TryGetValue(source, out var from) || !positions.TryGetValue(target, out var to))
                continue;
            var start = (from.X + sizeOf(source).Width / 2, from.Y);
            var end = (to.X - sizeOf(target).Width / 2, to.Y);
            double low = Math.Min(start.Item1, end.Item1), high = Math.Max(start.Item1, end.Item1);
            double lowest = Math.Min(start.Item2, end.Item2), highest = Math.Max(start.Item2, end.Item2);
            int first = Array.BinarySearch(centres, low - widest);
            if (first < 0)
                first = ~first;
            var blockers = new List<string>();
            for (int columnIndex = first; columnIndex < columns.Length && centres[columnIndex] <= high + widest && (everyBlocker || blockers.Count == 0); columnIndex++)
            {
                var column = columns[columnIndex];
                // the first panel (from the top) whose bottom is not above the wire's highest point
                int lowIndex = 0, highIndex = column.Length;
                while (lowIndex < highIndex)
                {
                    int middle = (lowIndex + highIndex) / 2;
                    if (column[middle].Box.Bottom > highest)
                        lowIndex = middle + 1;
                    else
                        highIndex = middle;
                }
                for (int index = lowIndex; index < column.Length && column[index].Box.Top >= lowest; index++)
                {
                    var (id, box) = column[index];
                    if (id == source || id == target || !CrossesBox(start, end, box))
                        continue;
                    blockers.Add(id);
                    if (!everyBlocker)
                        break;
                }
            }
            if (blockers.Count > 0)
                hitting.Add((source, target, from.Z == 0 && to.Z == 0, blockers));
        }
        return hitting;
    }

    /// <summary>The wires as drawn: each relayed wire as its two halves through the relay.</summary>
    public static IEnumerable<(string Source, string Target)> DrawnWires(LayoutGraph graph)
    {
        var relayed = new Dictionary<(string, string), Queue<string>>();
        foreach (var (relay, ends) in graph.RelayEnds)
        {
            if (!relayed.TryGetValue(ends, out var queue))
                relayed[ends] = queue = new Queue<string>();
            queue.Enqueue(relay);
        }
        foreach (var wire in graph.Wires)
        {
            if (relayed.TryGetValue(wire, out var queue) && queue.Count > 0)
            {
                var relay = queue.Dequeue();
                yield return (wire.Source, relay);
                yield return (relay, wire.Target);
            }
            else
                yield return wire;
        }
    }

    /// <summary>The panel of a node at position (its centre), shrunk by margin on every side: (left, bottom, right, top).</summary>
    public static (double Left, double Bottom, double Right, double Top) BoxOf(NodePosition position, PanelSize size, double margin = 0) =>
        (position.X - size.Width / 2 + margin, position.Y - size.Height / 2 + margin, position.X + size.Width / 2 - margin, position.Y + size.Height / 2 - margin);

    /// <summary>(width, height) in metres of the box around every panel.</summary>
    public static (double Width, double Height) Extent(IReadOnlyDictionary<string, NodePosition> positions, Func<string, PanelSize> sizeOf)
    {
        if (positions.Count == 0)
            return (0, 0);
        var boxes = positions.Select(entry => BoxOf(entry.Value, sizeOf(entry.Key))).ToList();
        return (boxes.Max(box => box.Right) - boxes.Min(box => box.Left), boxes.Max(box => box.Top) - boxes.Min(box => box.Bottom));
    }
}
