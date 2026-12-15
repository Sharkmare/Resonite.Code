using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

public static partial class Transpiler
{
    private sealed partial class Session
    {
        private void WriteObject(ObjectBuild build)
        {
            Writer.Comments(build.Comments, build.Position);
            var header = "object " + RcodeLexical.Name(build.Name) + (build.Id is null ? "" : " as " + build.Id);
            Writer.Open(header, build.Position);
            WriteSlotEntries(build.Root, new Scope(build, false));
            Writer.Close(build.Position);
        }

        private void WriteSlotEntries(SlotBuild slot, Scope scope)
        {
            foreach (var entry in slot.Entries)
            {
                Writer.Comments(entry.Comments, entry.Position);
                switch (entry)
                {
                    case PropertyEntry property:
                        if (Value(property.Value, scope) is { } propertyValue)
                            Writer.Line($"{property.Name} = {propertyValue}", property.Position);
                        break;
                    case ComponentEntry component:
                        WriteComponent(component, scope);
                        break;
                    case ChildEntry child:
                    {
                        var header = "slot " + RcodeLexical.Name(child.Slot.Name) + (child.Slot.Id is null ? "" : " as " + child.Slot.Id);
                        if (child.Slot.Entries.Count == 0)
                        {
                            Writer.Line(header, child.Position);
                            break;
                        }
                        Writer.Open(header, child.Position);
                        WriteSlotEntries(child.Slot, scope);
                        Writer.Close(child.Position);
                        break;
                    }
                    case SpaceEntry space:
                        Writer.Line("space " + RcodeLexical.Path(space.Name) + (space.Id is null ? "" : " as " + space.Id), space.Position);
                        break;
                    case VariableEntry variable:
                    {
                        var line = $"var {RcodeLexical.Path(variable.Path)}: {variable.Type}";
                        if (variable.Value is not null)
                        {
                            if (Value(variable.Value, scope) is not { } value)
                                break;
                            line += " = " + value;
                        }
                        Writer.Line(line + (variable.Id is null ? "" : " as " + variable.Id), variable.Position);
                        break;
                    }
                    case ExternalEntry external:
                        WriteExternal(external, scope);
                        break;
                    case GraphEntry graph:
                        WriteGraph(graph, slot.Owner);
                        break;
                }
            }
        }

        private void WriteComponent(ComponentEntry component, Scope scope)
        {
            var header = component.Type + (component.Id is null ? "" : " as " + component.Id);
            if (component.Members is null)
            {
                Writer.Line(header, component.Position);
                return;
            }
            var members = MemberAssignments(component.Members, scope);
            if (members is null)
                return;
            Writer.Line(members.Count == 0 ? header + " {}" : $"{header} {{ {string.Join("; ", members)} }}", component.Position);
        }

        /// <summary>`{ Size: float3(1, 1, 1) }` as `Size = float3(1, 1, 1)` entries, or null when one was refused.</summary>
        private List<string>? MemberAssignments(TsObject members, Scope scope)
        {
            var assignments = new List<string>();
            bool refused = false;
            foreach (var property in members.Properties)
            {
                if (ReadPropertyValue(property) is not { } value || Value(value, scope) is not { } text)
                {
                    refused = true;
                    continue;
                }
                assignments.Add($"{property.Key} = {text}");
            }
            return refused ? null : assignments;
        }

        private void WriteExternal(ExternalEntry external, Scope scope)
        {
            var line = $"external {external.Id}: {external.Type} = {RcodeLexical.String(external.Path)}";
            if (external.Where is not null)
            {
                var where = MemberAssignments(external.Where, scope);
                if (where is null)
                    return;
                if (where.Count > 0)
                    line += " where " + string.Join(", ", where);
            }
            if (external.Index is not null)
            {
                if (external.Index is not TsNumber number || RcodeLexical.Number(number.Text) is not { } index || !index.All(char.IsDigit))
                {
                    Refuse(RefusalCodes.UnsupportedSyntax, external.Index.Position, "an external's index is a whole number, counted from 1");
                    return;
                }
                line += " index " + index;
            }
            Writer.Line(line, external.Position);
        }

        /// <summary>A value of a member, property or variable: Resonite Code's value grammar, with element ids as references.</summary>
        private string? Value(TsExpression expression, Scope scope) => Expression(expression, scope with { Mode = ExpressionMode.Value })?.Text;
    }
}
