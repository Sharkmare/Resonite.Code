using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;
using Resonite.Code.Ui;

namespace Resonite.Code.Checking;

// FieldType is set for "@id.Member" when the field's value type is known.
internal sealed record ResolvedReference(ObjectElement Element, bool IsMember, string? FieldType);

internal sealed partial class ObjectChecker(Catalog catalog, FindingList findings, IReadOnlyDictionary<string, ModuleDeclaration> modules, UiVocabulary? uiVocabulary = null)
{
    private const string ValueVariable = "DynamicValueVariable";
    private const string ReferenceVariable = "DynamicReferenceVariable";
    private const string Space = "DynamicVariableSpace";

    private readonly List<(ObjectComponent Component, MemberAssignment Assignment)> _pendingMembers = [];
    private readonly List<GraphDeclaration> _graphs = [];
    private readonly HashSet<string> _usedIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourcePosition> _drivenFields = new(StringComparer.Ordinal);
    private ObjectModel _model = null!;

    public ObjectModel Check(ObjectDeclaration declaration)
    {
        var root = new ObjectSlot(declaration.Name, declaration.Id, declaration.Position);
        _model = new ObjectModel(declaration, root);
        Register(declaration.Id, id => new SlotElement(id, root, declaration.Position), declaration.Position);
        CollectSlot(root, declaration.Items);

        foreach (var (component, assignment) in _pendingMembers)
            CheckMember(component, assignment);
        foreach (var graph in _graphs)
            new GraphChecker(catalog, findings, modules, this).CheckGraph(graph);
        CheckEngineAdditions(root);

        foreach (var element in _model.Elements.Values.OfType<ExternalElement>())
            if (!_usedIds.Contains(element.Id))
                findings.Warning(FindingCodes.UnusedExternal, element.Position, $"external {element.Id} is declared and nothing in object {declaration.Name} refers to it");
        return _model;
    }

    public ObjectModel Model => _model;

    private static string? FieldType(CatalogMember member) => member.Kind switch
    {
        MemberKind.Field => member.Type,
        MemberKind.Reference => member.Target,
        _ => null,
    };

    /// <summary>Only an element the text writes into the list exists in the engine, so only it can be read.</summary>
    private ResolvedReference? ResolveElementMember(ReferenceExpression reference, ObjectElement element, CatalogMember list, int listIndex)
    {
        var listName = reference.Members[0];
        if (reference.Members.Count == 1)
            return ResolveFieldElement(reference, element, list, listIndex);
        if (list.Kind != MemberKind.StructList || list.Value?.Type is not { } elementType || catalog.SyncObjectMembers(elementType) is not { } elementMembers)
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: {listName} is not a list of structures, so it has no element members to reference");
            return null;
        }

        if (element is not ComponentElement { Component: var component })
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: this object does not write the lists of an external, so it names no element of one");
            return null;
        }

        var written = WrittenItems(component, listName);
        if (listIndex >= written)
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position,
                $"{reference}: this object writes {written} element(s) into {listName}, so [{listIndex}] names none");
            return null;
        }

        var name = reference.Members[1];
        if (!elementMembers.TryGetValue(name, out var elementMember))
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: an element of {listName} ({elementType}) has no member '{name}'{Checker.Suggest(name, elementMembers.Keys)}");
            return null;
        }

        if (reference.Members.Count > 2)
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: {listName}[{listIndex}].{name} is the deepest member a reference reaches");
            return null;
        }

        return new ResolvedReference(element, true, FieldType(elementMember));
    }

    /// <summary>A field element has a length to check only when the text writes its list.</summary>
    private ResolvedReference? ResolveFieldElement(ReferenceExpression reference, ObjectElement element, CatalogMember list, int listIndex)
    {
        var listName = reference.Members[0];
        if (list.Kind == MemberKind.StructList)
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: an element of {listName} is a structure, referenced through one of its members: @{reference.Id}.{listName}[{listIndex}].Member");
            return null;
        }

        if (list.Kind is not (MemberKind.List or MemberKind.ReferenceList))
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: {listName} is not a list");
            return null;
        }

        var written = element is ComponentElement { Component: var component } ? WrittenLength(component, listName) : null;
        if (written is { } length && listIndex >= length)
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: this object writes {length} element(s) into {listName}, so [{listIndex}] names none");
            return null;
        }

        return new ResolvedReference(element, true, list.Kind == MemberKind.List ? list.Type : list.Target);
    }

    private int? WrittenLength(ObjectComponent component, string listName) =>
        _pendingMembers.LastOrDefault(pending => ReferenceEquals(pending.Component, component) && pending.Assignment.Name == listName).Assignment?.Value
            is ListExpression list ? list.Items.Count : null;

    private int WrittenItems(ObjectComponent component, string listName) =>
        _pendingMembers.LastOrDefault(pending => ReferenceEquals(pending.Component, component) && pending.Assignment.Name == listName).Assignment?.Value
            is ListExpression list ? list.Items.Count : 0;

    public ResolvedReference? Resolve(ReferenceExpression reference)
    {
        if (!_model.Elements.TryGetValue(reference.Id, out var element))
        {
            findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference} names nothing in object {_model.Declaration.Name}");
            return null;
        }

        _usedIds.Add(reference.Id);
        if (reference.Members.Count == 0)
            return new ResolvedReference(element, false, null);

        var first = reference.Members[0];
        switch (element)
        {
            case SlotElement or ExternalElement { IsSlot: true }:
                if (reference.Members.Count == 1 && SlotProperties.ReadableType(first) is { } slotType)
                    return new ResolvedReference(element, true, slotType);
                findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: a slot has no field '{string.Join(".", reference.Members)}'; it has Name, {string.Join(", ", SlotProperties.Types.Keys)}");
                return null;
            case ComponentElement { Component.Binding: null } or ExternalElement { Binding: null }:
                return new ResolvedReference(element, true, null);
            case ComponentElement or ExternalElement:
                var binding = element is ComponentElement component ? component.Component.Binding! : ((ExternalElement)element).Binding!;
                if (binding.Member(first) is not { } member)
                {
                    findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: {binding.DisplayName} has no member '{first}'{Checker.Suggest(first, binding.MemberNames)}");
                    return null;
                }

                if (reference.ListIndex is { } listIndex)
                    return ResolveElementMember(reference, element, member, listIndex);
                if (reference.Members.Count > 1)
                {
                    if (member.Kind == MemberKind.Struct)
                        return new ResolvedReference(element, true, null);
                    var indexHint = member.Kind == MemberKind.StructList ? $"; an element's member is reached through its index: @{reference.Id}.{first}[0].{reference.Members[1]}" : "";
                    findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: {first} is not a structure with members of its own{indexHint}");
                    return null;
                }

                return new ResolvedReference(element, true, FieldType(member));
            case UiElementElement:
                return new ResolvedReference(element, true, null);
            default:
                findings.Error(FindingCodes.UndefinedReference, reference.Position, $"{reference}: a graph has no members to reference");
                return null;
        }
    }

    public void CheckReferenceTarget(ReferenceExpression reference, ResolvedReference resolved, string target, string owner)
    {
        var problem = TargetProblem(resolved, target);
        if (problem is not null)
            findings.Error(FindingCodes.ReferenceType, reference.Position, $"{owner} points at {target}, and {reference} is {problem}");
    }

    public void RecordDrive(ReferenceExpression reference, SourcePosition position)
    {
        var key = reference.ToString();
        if (_drivenFields.TryGetValue(key, out var first))
            findings.Error(FindingCodes.DriveConflict, position, $"{key} is driven twice; the first drive is at {first}, and a field takes one driver");
        else
            _drivenFields[key] = position;
    }

    private string? TargetProblem(ResolvedReference resolved, string target)
    {
        var element = resolved.Element;
        if (target == "Slot")
            return !resolved.IsMember && element is SlotElement or ExternalElement { IsSlot: true } ? null : Describe(resolved);
        if (target == "User")
            return "not a user: an object holds no users, so a User is found by a graph at run time";
        foreach (var wrapper in new[] { "IField<", "IValue<" })
        {
            if (!target.StartsWith(wrapper, StringComparison.Ordinal) || !target.EndsWith('>'))
                continue;
            var valueType = target[wrapper.Length..^1];
            if (!resolved.IsMember)
                return Describe(resolved);
            return resolved.FieldType is null || resolved.FieldType == valueType ? null : $"a field holding {resolved.FieldType}";
        }

        if (!catalog.KnowsTarget(target))
            return null;
        if (resolved.IsMember)
            return Describe(resolved);
        var binding = element switch
        {
            ComponentElement component => component.Component.Binding,
            ExternalElement external => external.Binding,
            _ => null,
        };
        if (element is ComponentElement { Component.Binding: null } or ExternalElement { Binding: null, IsSlot: false })
            return null;
        return binding is not null && binding.Implements(target) ? null : Describe(resolved);
    }

    private static string Describe(ResolvedReference resolved) => resolved switch
    {
        { IsMember: true, FieldType: { } type } => $"a field holding {type}",
        { IsMember: true } => "a field",
        { Element: SlotElement or ExternalElement { IsSlot: true } } => "a slot",
        { Element: ComponentElement component } => $"a {component.Component.Binding?.DisplayName ?? TypeText.Format(component.Component.Type)}",
        { Element: ExternalElement external } => $"a {TypeText.Format(external.Item.Type)}",
        _ => "a graph",
    };

    private void CollectSlot(ObjectSlot slot, IReadOnlyList<SlotItem> items)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case PropertyItem property:
                    CheckProperty(property);
                    slot.Properties.Add(property);
                    break;
                case ComponentItem componentItem:
                {
                    var component = AddComponent(slot, componentItem.Type, componentItem.Id, componentItem.Position);
                    foreach (var assignment in componentItem.Members)
                        _pendingMembers.Add((component, assignment));
                    break;
                }

                case SlotDeclaration child:
                {
                    var childSlot = new ObjectSlot(child.Name, child.Id, child.Position);
                    slot.Children.Add(childSlot);
                    Register(child.Id, id => new SlotElement(id, childSlot, child.Position), child.Position);
                    CollectSlot(childSlot, child.Items);
                    break;
                }

                case SpaceItem space:
                {
                    if (!Checker.IsValidVariableName(space.Name) || space.Name.Contains('/'))
                        findings.Error(FindingCodes.VariablePath, space.Position, $"the space name '{space.Name}' holds a character the engine refuses");
                    var component = AddComponent(slot, new TypeName(Space, [], false, space.Position), space.Id, space.Position);
                    _pendingMembers.Add((component, new MemberAssignment("SpaceName", new LiteralExpression(LiteralKind.String, space.Name, space.Position), space.Position)));
                    break;
                }

                case VariableItem variable:
                    AddVariable(slot, variable);
                    break;
                case ExternalItem external:
                    AddExternal(external);
                    break;
                case UiSlotItem nested:
                    CollectUi(slot, nested.Ui);
                    break;
                case GraphDeclaration graph:
                    slot.Graphs.Add(graph);
                    _graphs.Add(graph);
                    Register(graph.Id, id => new GraphElement(id, graph, graph.Position), graph.Position);
                    break;
            }
        }
    }

    private void CollectUi(ObjectSlot slot, UiDeclaration ui)
    {
        slot.Uis.Add(ui);
        UiChecker.Check(ui, findings, uiVocabulary);
        foreach (var element in UiChecker.ReferencableElements(ui))
        {
            Register(element.Id, id => new UiElementElement(id, element, element.Position), element.Position);
            string slotId = element.Id + UiLowering.SlotIdSuffix;
            Register(slotId, id => new SlotElement(id, new ObjectSlot(element.Type, id, element.Position), element.Position), element.Position);
        }
    }

    /// <summary>Warns of components the engine adds on attach, which the slot holds though the text omits them.</summary>
    private void CheckEngineAdditions(ObjectSlot slot)
    {
        for (var index = 0; index < slot.Components.Count; index++)
        {
            var component = slot.Components[index];
            if (component.Binding is not { Definition.Attaches: { } attaches } binding)
                continue;
            var name = binding.DisplayName;
            foreach (var attach in attaches)
            {
                var added = binding.Substitute(attach.Component)!;
                var before = slot.Components.Take(index).Any(other => Provides(other, added));
                var after = slot.Components.Skip(index + 1).Any(other => Provides(other, added));
                switch (attach.When)
                {
                    case "missing" when !before && after:
                        findings.Warning(FindingCodes.EngineAdds, component.Position,
                            $"the engine adds {Article(added)} when it attaches {name}, so the {added} written after it is a second one; write it before {name}");
                        break;
                    case "missing" when !before:
                        findings.Warning(FindingCodes.EngineAdds, component.Position,
                            $"the engine adds {Article(added)} to this slot when it attaches {name}; write {added} before {name} so the text holds what the slot will");
                        break;
                    case "always":
                        findings.Warning(FindingCodes.EngineAdds, component.Position,
                            $"the engine adds {Article(added)} of its own to this slot when it attaches {name}, so the slot holds one {added} more than the text writes");
                        break;
                    case "conditional" when !before && !after:
                        findings.Warning(FindingCodes.EngineAdds, component.Position,
                            $"the engine may add {Article(added)} to this slot when it attaches {name}, on a condition it checks then");
                        break;
                }
            }
        }

        foreach (var child in slot.Children)
            CheckEngineAdditions(child);
    }

    private static string Article(string name) => ("AEIOU".Contains(name[0]) ? "an " : "a ") + name;

    private static bool Provides(ObjectComponent component, string type) =>
        component.Binding is { } binding && binding.Implements(type);

    private void CheckProperty(PropertyItem property)
    {
        if (!SlotProperties.Types.TryGetValue(property.Name, out var type))
        {
            var hint = property.Name == "Name" ? "; a slot's name is written on its slot line" : Checker.Suggest(property.Name, SlotProperties.Types.Keys);
            findings.Error(FindingCodes.SlotProperty, property.Position, $"a slot has no property '{property.Name}'{hint}");
            return;
        }

        // One number scales all three axes.
        if (property.Name == "Scale" && ValueShapes.Check(property.Value, "float", catalog) is null)
            return;
        if (ValueShapes.Check(property.Value, type, catalog) is { } problem)
            findings.Error(FindingCodes.SlotProperty, property.Position, $"{property.Name}: {problem}");
    }

    private ObjectComponent AddComponent(ObjectSlot slot, TypeName type, string? id, SourcePosition position)
    {
        var binding = Bind(type);
        var component = new ObjectComponent(type, binding, id, position);
        slot.Components.Add(component);
        Register(id, registeredId => new ComponentElement(registeredId, component, position), position);
        return component;
    }

    private BoundComponent? Bind(TypeName type)
    {
        var definition = catalog.FindComponent(type.Name, type.Arguments.Count);
        if (definition is null)
        {
            var names = catalog.Components.Keys.Select(Catalog.KeyBaseName);
            findings.Error(FindingCodes.UnknownComponent, type.Position,
                $"the catalog has no component {TypeText.Format(type)} with {type.Arguments.Count} type argument(s){Checker.Suggest(type.Name, names)}");
            return null;
        }

        var argumentsKnown = true;
        foreach (var argument in type.Arguments)
        {
            if (ValueShapes.IsKnownType(TypeText.Format(argument), catalog))
                continue;
            findings.Error(FindingCodes.UnknownType, argument.Position, $"{TypeText.Format(argument)} in {TypeText.Format(type)} is not a type the catalog knows{Checker.Suggest(argument.Name, catalog.Types.Keys)}");
            argumentsKnown = false;
        }

        if (!argumentsKnown)
            return null;
        TypeArguments.Check(type.Name, type.Arguments.Select(TypeText.Format).ToList(), TypeArguments.Of(definition),
            (name, count) => catalog.FindComponent(name, count) is { } twin ? TypeArguments.Of(twin) : null, catalog, type.Position, findings);
        return new BoundComponent(definition, type.Arguments);
    }

    private void AddVariable(ObjectSlot slot, VariableItem variable)
    {
        if (Checker.VariablePathProblem(variable.Path) is { } problem)
            findings.Error(FindingCodes.VariablePath, variable.Position, problem);
        var typeText = TypeText.Format(variable.Type);
        if (_model.Variables.ContainsKey(variable.Path))
            findings.Error(FindingCodes.VariableTwice, variable.Position, $"the variable {variable.Path} is declared twice in object {_model.Declaration.Name}");
        else
            _model.Variables[variable.Path] = typeText;

        var isValue = ValueShapes.IsValueTypeName(typeText, catalog);
        var componentType = new TypeName(isValue ? ValueVariable : ReferenceVariable, [variable.Type], false, variable.Position);
        var component = AddComponent(slot, componentType, variable.Id, variable.Position);
        _pendingMembers.Add((component, new MemberAssignment("VariableName", new LiteralExpression(LiteralKind.String, variable.Path, variable.Position), variable.Position)));
        if (variable.Value is not null)
            _pendingMembers.Add((component, new MemberAssignment(isValue ? "Value" : "Reference", variable.Value, variable.Value.Position)));
    }

    private void AddExternal(ExternalItem external)
    {
        BoundComponent? binding = null;
        var isSlot = external.Type.Name == "Slot" && external.Type.Arguments.Count == 0;
        if (!isSlot)
            binding = Bind(external.Type);
        Register(external.Id, id => new ExternalElement(id, external, binding, external.Position), external.Position);
        if (isSlot && external.Where.Count > 0)
            findings.Error(FindingCodes.UnknownMember, external.Position, $"external {external.Id} is a slot; 'where' picks among components");
        if (binding is null)
            return;
        foreach (var condition in external.Where)
        {
            if (binding.Member(condition.Name) is not { } member)
                findings.Error(FindingCodes.UnknownMember, condition.Position, $"{binding.DisplayName} has no member '{condition.Name}'{Checker.Suggest(condition.Name, binding.MemberNames)}");
            else if (member.Kind != MemberKind.Field)
                findings.Error(FindingCodes.MemberKind, condition.Position, $"'where' compares values, and {binding.DisplayName}.{condition.Name} is not a value field");
            else if (ValueShapes.Check(condition.Value, member.Type!, catalog) is { } problem)
                findings.Error(FindingCodes.ValueShape, condition.Position, $"{binding.DisplayName}.{condition.Name} is a {member.Type}: {problem}");
        }
    }

    private void Register(string? id, Func<string, ObjectElement> create, SourcePosition position)
    {
        if (id is null)
            return;
        if (_model.Elements.ContainsKey(id))
        {
            findings.Error(FindingCodes.DuplicateId, position, $"the id '{id}' is given twice in object {_model.Declaration.Name}");
            return;
        }

        _model.Elements[id] = create(id);
    }

    private void CheckMember(ObjectComponent component, MemberAssignment assignment)
    {
        var binding = component.Binding;
        if (binding is null)
            return;
        var owner = $"{binding.DisplayName}.{assignment.Name}";
        if (binding.Member(assignment.Name) is not { } member)
        {
            findings.Error(FindingCodes.UnknownMember, assignment.Position, $"{binding.DisplayName} has no member '{assignment.Name}'{Checker.Suggest(assignment.Name, binding.MemberNames)}");
            return;
        }

        if (component.Members.Any(existing => existing.Member.Name == member.Name))
        {
            findings.Error(FindingCodes.DuplicateId, assignment.Position, $"{owner} is set twice");
            return;
        }

        var value = assignment.Value;
        if (!CheckMemberValue(member, value, owner, assignment.Position))
            return;
        component.Members.Add(new ObjectMemberValue(member, value, assignment.Position));
    }

    private bool CheckValue(Expression value, string type, string owner)
    {
        if (value is ReferenceExpression)
        {
            findings.Error(FindingCodes.MemberKind, value.Position, $"{owner} holds a {type} and takes a value, not a reference");
            return false;
        }

        if (value is ListExpression)
        {
            findings.Error(FindingCodes.MemberKind, value.Position, $"{owner} holds one {type}, not a list");
            return false;
        }

        if (ValueShapes.Check(value, type, catalog) is not { } problem)
            return true;
        findings.Error(FindingCodes.ValueShape, value.Position, $"{owner} is a {type}: {problem}");
        return false;
    }

    private bool CheckReferenceValue(Expression value, string target, string owner)
    {
        if (value is LiteralExpression { Kind: LiteralKind.Null })
            return true;
        if (value is not ReferenceExpression reference)
        {
            findings.Error(FindingCodes.MemberKind, value.Position, $"{owner} is a reference to {target} and takes @id or null");
            return false;
        }

        if (Resolve(reference) is not { } resolved)
            return false;
        var before = findings.Items.Count;
        CheckReferenceTarget(reference, resolved, target, owner);
        return findings.Items.Count == before;
    }
}
