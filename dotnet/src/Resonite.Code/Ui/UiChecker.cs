using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Ui;

/// <summary>Checks what a ui block's text alone decides: structure, ids, references, press places.</summary>
internal static class UiChecker
{
    private static readonly string[] PressTypes = ["button", "checkbox"];
    private static readonly string[] LiveOnlyProps = ["parentId", "atomic", "dryRun", "verify", "verifyStrict", "verifyFrames"];

    private sealed record Declared(UiElement Element, int Order, bool InRepeatTemplate);

    public static LoweredUi? Check(UiDeclaration ui, FindingList findings, UiVocabulary? vocabulary = null)
    {
        var problems = new List<UiProblem>();
        var lowered = UiLowering.Lower(ui, problems);
        foreach (var problem in problems)
            findings.Error(FindingCodes.UiValue, problem.Position, problem.Message);

        if (ui.Roots.Count == 0)
            findings.Error(FindingCodes.UiStructure, ui.Position, "a ui holds one canvas and this one holds none");
        foreach (var extra in ui.Roots.Skip(1))
            findings.Error(FindingCodes.UiStructure, extra.Position, "a ui holds one canvas; put this element inside it");
        if (ui.Roots.Count > 0 && ui.Roots[0].Type != "canvas")
            findings.Error(FindingCodes.UiStructure, ui.Roots[0].Position, $"a ui starts at a canvas, not a {ui.Roots[0].Type}");

        var declared = new Dictionary<string, Declared>(StringComparer.Ordinal);
        var orders = new Dictionary<UiElement, int>(ReferenceEqualityComparer.Instance);
        int order = 0;
        foreach (var root in ui.Roots)
            Declare(root, false, declared, orders, ref order, findings);
        foreach (var root in ui.Roots)
            CheckReferences(root, declared, orders, findings);
        if (vocabulary is not null)
            CheckNames(ui, vocabulary, findings);
        return lowered;
    }

    private static void CheckNames(UiDeclaration ui, UiVocabulary vocabulary, FindingList findings)
    {
        foreach (var sheet in ui.Styles)
            CheckStyleKeys(sheet.Entries, vocabulary, findings);
        foreach (var root in ui.Roots)
            CheckElementNames(root, vocabulary, findings);
    }

    private static void CheckStyleKeys(IReadOnlyList<UiProp> entries, UiVocabulary vocabulary, FindingList findings)
    {
        foreach (var entry in entries.Where(entry => entry.Name != "use" && !vocabulary.StyleKeys.Contains(entry.Name)))
            findings.Error(FindingCodes.UiVocabulary, entry.Position, $"{entry.Name} is not a style key; keys: {string.Join(", ", vocabulary.StyleKeys)}");
    }

    private static void CheckElementNames(UiElement element, UiVocabulary vocabulary, FindingList findings)
    {
        if (!vocabulary.Types.TryGetValue(element.Type, out var names))
        {
            findings.Error(FindingCodes.UiVocabulary, element.Position, $"{element.Type} is not a UIX element type; types: {string.Join(", ", vocabulary.Types.Keys)}");
        }
        else
        {
            foreach (var prop in element.Props.Where(prop => !names.Props.Contains(prop.Name)))
                findings.Error(FindingCodes.UiVocabulary, prop.Position, $"{prop.Name} is not a prop of {element.Type}; props: {string.Join(", ", names.Props)}");
            if (element.Bind is not null && !names.Bind)
                findings.Error(FindingCodes.UiPlacement, element.Bind.Position, $"a {element.Type} takes no bind");
            if (element.Children.Count > 0 && !names.Container && element.Type is not ("canvas" or "repeat"))
                findings.Error(FindingCodes.UiStructure, element.Children[0].Position, $"a {element.Type} holds no children");
            if (vocabulary.ValueTypes.TryGetValue(element.Type, out var valid)
                && element.Props.FirstOrDefault(prop => prop.Name == "valueType") is { Value: LiteralExpression { Kind: LiteralKind.String } literal } valueType
                && !valid.Contains((string)literal.Value!))
                findings.Error(FindingCodes.UiVocabulary, valueType.Position, $"{literal.Value} is not a {element.Type} value type; types: {string.Join(", ", valid)}");
        }

        if (element.Style?.Inline is { } inline)
            CheckStyleKeys(inline, vocabulary, findings);
        foreach (var child in element.Children)
            CheckElementNames(child, vocabulary, findings);
    }

    /// <summary>The elements a graph in the enclosing object can name: those with an id outside a repeat template.</summary>
    internal static IEnumerable<UiElement> ReferencableElements(UiDeclaration ui) => ui.Roots.SelectMany(Referencable);

    private static IEnumerable<UiElement> Referencable(UiElement element)
    {
        if (element.Type == "repeat")
            return [];
        return (element.Id is null ? [] : new[] { element }).Concat(element.Children.SelectMany(Referencable));
    }

    private static void Declare(UiElement element, bool inTemplate, Dictionary<string, Declared> declared, Dictionary<UiElement, int> orders, ref int order, FindingList findings)
    {
        order++;
        orders[element] = order;
        if (element.Id is not null && !declared.TryAdd(element.Id, new Declared(element, order, inTemplate)))
            findings.Error(FindingCodes.DuplicateId, element.Position, $"the id {element.Id} is already used by another element");
        if (element.Id is not null && element.Id.EndsWith(UiLowering.SlotIdSuffix, StringComparison.Ordinal))
            findings.Error(FindingCodes.UiStructure, element.Position, $"an id ends in {UiLowering.SlotIdSuffix} only for the slot of another element");
        foreach (var prop in element.Props.Where(prop => LiveOnlyProps.Contains(prop.Name)))
            findings.Error(FindingCodes.UiStructure, prop.Position, $"{prop.Name} belongs to a live build and has no meaning in a saved object");
        if (element.Presses.Count > 0 && !PressTypes.Contains(element.Type))
            findings.Error(FindingCodes.UiPlacement, element.Presses[0].Position, $"press stands on a button or a checkbox, not on a {element.Type}");
        if (element.Type == "repeat" && element.Id is not null)
            findings.Error(FindingCodes.UiStructure, element.Position, "a repeat owns no slot, so it has no id; put ids on the template");
        foreach (var child in element.Children)
            Declare(child, inTemplate || element.Type == "repeat", declared, orders, ref order, findings);
    }

    private static void CheckReferences(UiElement element, Dictionary<string, Declared> declared, Dictionary<UiElement, int> orders, FindingList findings)
    {
        int ownOrder = orders[element];
        if (element.Bind?.Target is ReferenceExpression bound)
            CheckReference(bound, declared, findings, requireEarlier: ownOrder, "bind");
        foreach (var press in element.Presses)
        {
            if (press.Target is not null)
                CheckReference(press.Target, declared, findings, requireEarlier: null, "press");
            foreach (var entry in press.Options?.Entries ?? [])
                if (entry.Value is ReferenceExpression target)
                    CheckReference(target, declared, findings, requireEarlier: null, "press");
        }

        foreach (var child in element.Children)
            CheckReferences(child, declared, orders, findings);
    }

    private static void CheckReference(ReferenceExpression reference, Dictionary<string, Declared> declared, FindingList findings, int? requireEarlier, string use)
    {
        if (!declared.TryGetValue(reference.Id, out var target))
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{use} names @{reference.Id}, and no element of this ui has that id");
        else if (target.InRepeatTemplate)
            findings.Error(FindingCodes.UiPlacement, reference.Position, $"{use} names @{reference.Id}, which stands in a repeat template and exists once per copy");
        else if (requireEarlier is { } own && target.Order >= own)
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{use} names @{reference.Id}, which is declared after this element; a bind takes an element declared earlier");
    }
}
