using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Link;

namespace Resonite.Code.Tests;

public sealed class GraphTextTests
{
    [Fact]
    public void AGraphBuiltByHandIsWrittenAsBlockLines()
    {
        var catalog = TestCatalog.Instance;
        var shape = new GraphShape();
        shape.Nodes.Add(new ShapeNode("user", "HostUser", new Dictionary<string, ShapeValue>()));
        shape.Nodes.Add(new ShapeNode("number", "ValueInput<int>", new Dictionary<string, ShapeValue> { ["Value"] = new ShapeLiteral(new JsonObject { ["value"] = 3 }) }));
        var nodes = new Dictionary<string, GraphNode>
        {
            ["user"] = new(catalog.Nodes["HostUser"], "runner", []),
            ["number"] = new(catalog.Nodes["ValueInput<T>"], "count", ["int"]),
        };

        var lines = GraphText.Write(shape, nodes, field => field["value"]!.ToJsonString());

        Assert.Equal(["let runner = HostUser()", "let count = ValueInput<int>(Value = 3)"], lines);
    }
}
