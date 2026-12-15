using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

// LSP CompletionItemKind values used here.
public enum CompletionItemKind
{
    Field = 5,
    Class = 7,
    Property = 10,
    EnumMember = 20,
    Keyword = 14,
    Event = 23,
    TypeParameter = 25,
}

public sealed record Completion(string Label, CompletionItemKind Kind, string? Detail);

// What the catalog says about a place: the completions it offers and the hover text for a word.
public sealed class CatalogAnswers(Catalog catalog)
{
    private static readonly string[] TopLevelKeywords = ["object", "graph", "module"];
    private static readonly string[] SlotKeywords = ["slot", "space", "var", "external", "graph"];
    private static readonly string[] GraphKeywords = ["runs", "in", "out", "let", "when", "drive", "if", "else", "fire", "emit", "true", "false", "null"];

    public IReadOnlyList<Completion> Complete(CursorContext context) => context.Kind switch
    {
        ContextKind.TopLevel => Keywords(TopLevelKeywords),
        ContextKind.SlotItem => Keywords(SlotKeywords)
            .Concat(SlotProperties.Types.Select(property => new Completion(property.Key, CompletionItemKind.Property, property.Value)))
            .Concat(ComponentNames()).ToList(),
        ContextKind.ComponentMember => Component(context) is { } component
            ? component.MemberNames.Select(name => MemberCompletion(component.Member(name)!)).ToList()
            : [],
        ContextKind.MemberValue => MemberValues(context),
        ContextKind.Type => catalog.Types.Keys.Select(name => new Completion(name, CompletionItemKind.TypeParameter, catalog.Types[name].Kind.ToString().ToLowerInvariant()))
            .Concat(ComponentNames()).ToList(),
        ContextKind.GraphItem => Keywords(GraphKeywords).Concat(NodeNames()).ToList(),
        ContextKind.Port => Node(context) is { } node
            ? node.Inputs.Concat(node.References).Select(port => new Completion(port.Key, CompletionItemKind.Field, port.Value)).ToList()
            : [],
        ContextKind.Output => Node(context) is { } outputs
            ? outputs.Outputs.Where(port => port.Key != "*").Select(port => new Completion(port.Key, CompletionItemKind.Field, port.Value))
                .Concat(outputs.ImpulseOutputs.Select(name => new Completion(name, CompletionItemKind.Event, "impulse"))).ToList()
            : [],
        _ => [],
    };

    // Markdown for the word at a place, read in the context the place is in. Null when the catalog has nothing.
    public string? Hover(CursorContext? context, string word)
    {
        if (context is not null)
        {
            switch (context.Kind)
            {
                case ContextKind.ComponentMember when Component(context)?.Member(word) is { } member:
                    return $"**{word}**: {Describe(member)}";
                case ContextKind.Port when Node(context) is { } node && (node.Inputs.TryGetValue(word, out var type) || node.References.TryGetValue(word, out type)):
                    return $"**{word}**: {(node.References.ContainsKey(word) ? "reference" : "input")} `{type}`";
                case ContextKind.Output when Node(context) is { } node:
                    if (node.Outputs.TryGetValue(word, out var outputType))
                        return $"**{word}**: output `{outputType}`";
                    if (node.ImpulseOutputs.Contains(word))
                        return $"**{word}**: impulse output";
                    break;
            }
        }

        var componentEntry = catalog.Components.Values.FirstOrDefault(component => Catalog.KeyBaseName(component.Name) == word);
        if (componentEntry is not null)
            return $"**component {componentEntry.Name}**\n\n`{componentEntry.Encoded}`\n\n"
                + string.Join("\n", componentEntry.Members.Values.Select(member => $"- {member.Name}: {Describe(member)}"));
        var nodeEntry = catalog.Nodes.Values.FirstOrDefault(node => Catalog.KeyBaseName(node.Name) == word);
        if (nodeEntry is not null)
            return NodeHover(nodeEntry);
        if (catalog.FindType(word) is { } typeEntry)
            return $"**type {word}**: {typeEntry.Kind.ToString().ToLowerInvariant()} `{typeEntry.Encoded}`"
                + (typeEntry.Values.Count > 0 ? "\n\n" + string.Join(", ", typeEntry.Values) : "");
        return null;
    }

    private static string NodeHover(CatalogNode node)
    {
        var lines = new List<string> { $"**node {node.Name}**" };
        if (node.Encoded.Length > 0)
            lines.Add($"`{node.Encoded}`");
        lines.AddRange(node.Inputs.Select(port => $"- input {port.Key}: `{port.Value}`"));
        lines.AddRange(node.References.Select(port => $"- reference {port.Key}: `{port.Value}`"));
        lines.AddRange(node.Outputs.Select(port => $"- output {port.Key}: `{port.Value}`"));
        lines.AddRange(node.Operations.Select(name => $"- operation {name}"));
        lines.AddRange(node.ImpulseOutputs.Select(name => $"- impulse output {name}"));
        if (node.Fires is { } fires)
            lines.Add($"- fires by itself on {fires.By}, runner `{fires.Port}`");
        return string.Join("\n", lines);
    }

    private static string Describe(CatalogMember member)
    {
        var text = member.Kind.ToString().ToLowerInvariant();
        if (member.Type is not null)
            text += $" `{member.Type}`";
        if (member.Target is not null)
            text += $" to `{member.Target}`";
        return member.NonPersistent ? text + ", not saved" : text;
    }

    private static Completion MemberCompletion(CatalogMember member) => new(member.Name, CompletionItemKind.Field, Describe(member));

    private static List<Completion> Keywords(IEnumerable<string> keywords) =>
        keywords.Select(keyword => new Completion(keyword, CompletionItemKind.Keyword, null)).ToList();

    private IEnumerable<Completion> ComponentNames() =>
        catalog.Components.Values.Select(component => new Completion(Catalog.KeyBaseName(component.Name), CompletionItemKind.Class, component.Name));

    private IEnumerable<Completion> NodeNames() =>
        catalog.Nodes.Values.Select(node => new Completion(Catalog.KeyBaseName(node.Name), CompletionItemKind.Class, node.Name));

    private List<Completion> MemberValues(CursorContext context)
    {
        if (Component(context)?.Member(context.Member!) is not { Type: { } type })
            return [];
        if (type == "bool")
            return Keywords(["true", "false"]);
        if (catalog.FindType(type) is { Kind: TypeKind.Enum } enumType)
            return enumType.Values.Select(value => new Completion(value, CompletionItemKind.EnumMember, type)).ToList();
        return [];
    }

    // A generic component's type arguments are unknown at a place, so its members keep their parameter names.
    private BoundComponent? Component(CursorContext context)
    {
        if (context.Owner is null || catalog.FindComponent(context.Owner, context.OwnerArgumentCount) is not { } definition)
            return null;
        var arguments = definition.TypeParameters.Select(parameter => new TypeName(parameter, [], false, default)).ToList();
        return new BoundComponent(definition, arguments);
    }

    private CatalogNode? Node(CursorContext context) =>
        context.Owner is null ? null : catalog.FindNode(context.Owner, context.OwnerArgumentCount);
}
