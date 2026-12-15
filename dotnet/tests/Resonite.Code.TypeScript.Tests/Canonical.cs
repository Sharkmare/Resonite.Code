using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Layout;
using Resonite.Code.Lowering;
using Resonite.Code.Syntax;

namespace Resonite.Code.TypeScript.Tests;

/// <summary>A text of an object model or a lowered graph with every source position left out, so a Resonite Code file
/// and the file its TypeScript twin gives compare equal exactly when they build the same thing.</summary>
internal static class Canonical
{
    public static string Dump(object? value)
    {
        var text = new StringBuilder();
        Write(value, text, 0);
        return text.ToString();
    }

    /// <summary>Every object of the file, its slots, components, members and ids, and every graph lowered to the nodes
    /// and wires the engine builds; then the file's own graphs and modules as checked syntax.</summary>
    public static string Build(CheckResult result, Catalog catalog)
    {
        var text = new StringBuilder();
        foreach (var model in result.Objects)
        {
            text.Append("object ").Append(Dump(model.Declaration.Name)).Append(" as ").Append(model.Declaration.Id).Append('\n');
            text.Append(Dump(model.Root)).Append('\n');
            foreach (var element in model.Elements.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                text.Append("element ").Append(element.Key).Append(' ').Append(element.Value.GetType().Name).Append('\n');
            foreach (var variable in model.Variables.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                text.Append("variable ").Append(variable.Key).Append(": ").Append(variable.Value).Append('\n');
            foreach (var graph in Graphs(model.Root))
                text.Append("lowered ").Append(graph.Name).Append('\n').Append(Lowered(graph, result, catalog, model)).Append('\n');
        }
        foreach (var graph in result.File!.Graphs)
            text.Append("graph ").Append(Dump(graph)).Append('\n').Append(Lowered(graph, result, catalog, null)).Append('\n');
        foreach (var module in result.File.Modules)
            text.Append("module ").Append(Dump(module)).Append('\n');
        return text.ToString();
    }

    // A graph the lowering does not take yet (a module use) is compared by its checked syntax alone, which Build
    // writes for every graph of the file; the lowering's message is left out, since it carries a source position.
    private static string Lowered(GraphDeclaration graph, CheckResult result, Catalog catalog, ObjectModel? owner)
    {
        try
        {
            return Dump(GraphLowering.Lower(graph, result, catalog, owner));
        }
        catch (LoweringException)
        {
            return "not lowered: " + Dump(graph);
        }
    }

    private static IEnumerable<GraphDeclaration> Graphs(ObjectSlot slot) => slot.Graphs.Concat(slot.Children.SelectMany(Graphs));

    private static void Write(object? value, StringBuilder text, int depth)
    {
        if (depth > 64)
            throw new InvalidOperationException("the value nests too deeply to be a tree");
        switch (value)
        {
            case null:
                text.Append("null");
                return;
            case string word:
                text.Append('"').Append(word).Append('"');
                return;
            case bool or Enum:
                text.Append(value);
                return;
            case IFormattable number:
                text.Append(number.ToString(null, CultureInfo.InvariantCulture));
                return;
            case CatalogMember member:
                text.Append("member:").Append(member.Name);
                return;
            case BoundComponent bound:
                text.Append("component:").Append(bound.DisplayName);
                return;
            case FluxGraph graph:
                text.Append("nodes ");
                Write(graph.Nodes, text, depth + 1);
                text.Append(" reads ");
                Write(graph.Reads, text, depth + 1);
                text.Append(" impulses ");
                Write(graph.Impulses, text, depth + 1);
                text.Append(" driven ");
                Write(graph.Driven.Order(StringComparer.Ordinal).ToList(), text, depth + 1);
                return;
            case IDictionary dictionary:
            {
                var entries = dictionary.Keys.Cast<object>().Select(key => (Key: Dump(key), Value: dictionary[key])).OrderBy(entry => entry.Key, StringComparer.Ordinal);
                text.Append('{');
                foreach (var (key, entry) in entries)
                {
                    text.Append(key).Append(':');
                    Write(entry, text, depth + 1);
                    text.Append(';');
                }
                text.Append('}');
                return;
            }
            case IEnumerable sequence:
                text.Append('[');
                foreach (var item in sequence)
                {
                    Write(item, text, depth + 1);
                    text.Append(',');
                }
                text.Append(']');
                return;
        }

        var type = value.GetType();
        text.Append(type.Name).Append('(');
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.PropertyType == typeof(SourcePosition) || property.Name == "EqualityContract" || property.GetIndexParameters().Length > 0)
                continue;
            text.Append(property.Name).Append('=');
            Write(property.GetValue(value), text, depth + 1);
            text.Append(' ');
        }
        text.Append(')');
    }
}
