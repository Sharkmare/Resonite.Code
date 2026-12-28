namespace Resonite.Code.Syntax;

internal static class StepTree
{
    // Each node step before the steps of its output blocks.
    public static IEnumerable<NodeStep> NodeSteps(this IReadOnlyList<Step> steps)
    {
        foreach (var step in steps)
        {
            if (step is NodeStep node)
            {
                yield return node;
                foreach (var nested in node.Outputs.SelectMany(block => block.Steps.NodeSteps()))
                    yield return nested;
            }
            else if (step is IfStep branch)
            {
                foreach (var nested in branch.Then.NodeSteps())
                    yield return nested;
                foreach (var nested in branch.Else?.NodeSteps() ?? [])
                    yield return nested;
            }
        }
    }
}
