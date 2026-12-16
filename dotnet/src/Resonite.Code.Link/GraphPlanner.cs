using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Lowering;
using Resonite.Code.Syntax;

namespace Resonite.Code.Link;

/// <summary>A graph of a checked object as lowered and laid out, the form a push writes.</summary>
public sealed record BuiltGraph(GraphDeclaration Declaration, ObjectSlot Parent, LayoutResult Layout, GraphShape Shape);

public static class GraphPlanner
{
    /// <summary>Every graph of the object in the order a push writes them, each lowered and laid out.</summary>
    public static IReadOnlyList<BuiltGraph> Build(ObjectModel model, CheckResult checkResult, Catalog catalog)
    {
        var built = new List<BuiltGraph>();
        Collect(model.Root, model, checkResult, catalog, built);
        return built;
    }

    private static void Collect(ObjectSlot slot, ObjectModel model, CheckResult checkResult, Catalog catalog, List<BuiltGraph> built)
    {
        foreach (var graph in slot.Graphs)
        {
            var layout = GraphLayout.LayOut(GraphLowering.Lower(graph, checkResult, catalog, model));
            built.Add(new BuiltGraph(graph, slot, layout, GraphShape.FromFlux(layout.Graph, catalog)));
        }

        foreach (var child in slot.Children)
            Collect(child, model, checkResult, catalog, built);
    }
}
