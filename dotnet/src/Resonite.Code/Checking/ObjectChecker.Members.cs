using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;

namespace Resonite.Code.Checking;

/// <summary>Checks a member's value of any kind, recursing through structures, dictionary entries and list elements.</summary>
internal sealed partial class ObjectChecker
{
    private const string LinearKey = "LinearKey";
    private const string CurveKey = "CurveKey";
    private const string KeyConstructor = "key";

    private bool CheckMemberValue(CatalogMember member, Expression value, string owner, SourcePosition position)
    {
        switch (member.Kind)
        {
            case MemberKind.Computed:
                findings.Error(FindingCodes.ComputedMember, position, $"{owner} is computed by the engine and cannot be set");
                return false;
            case MemberKind.Bag or MemberKind.Struct when member.Type is null:
                findings.Error(FindingCodes.UnsupportedMember, position, $"{owner} is {Unsupported(member)}, which the language does not write");
                return false;
            case MemberKind.Field:
                return CheckValue(value, member.Type!, owner);
            case MemberKind.Reference:
                return CheckReferenceValue(value, member.Target!, owner);
            case MemberKind.Drive:
                return CheckDriveValue(member, value, owner, position);
            case MemberKind.List:
                return Items(value, owner, position, "a list and takes [a, b, ...]") is { } values && values.All(item => CheckValue(item, member.Type!, owner));
            case MemberKind.ReferenceList:
                return Items(value, owner, position, "a list of references and takes [@a, @b, ...]") is { } references
                    && references.All(item => CheckReferenceValue(item, member.Target!, owner));
            case MemberKind.Type:
                return CheckTypeValue(value, owner);
            case MemberKind.TypeList:
                return Items(value, owner, position, "a list of types and takes [typeof(A), typeof(B), ...]") is { } types && types.All(item => CheckTypeValue(item, owner));
            case MemberKind.Array:
                return CheckArray(member, value, owner, position);
            case MemberKind.Struct or MemberKind.Playback:
                return CheckStruct(member, value, owner, position);
            case MemberKind.StructList:
                return Items(value, owner, position, "a list of structures and takes [{ ... }, { ... }]") is { } structures
                    && structures.Select((item, index) => CheckMemberValue(member.Value!, item, $"{owner}[{index}]", item.Position)).ToList().All(passed => passed);
            case MemberKind.Dictionary:
                return CheckDictionary(member, value, owner, position);
            case MemberKind.Delegate:
                return CheckDelegate(member, value, owner);
            case MemberKind.DelegateList:
                return Items(value, owner, position, "a list of methods and takes [@a.Method, ...]") is { } methods && methods.All(item => CheckDelegate(member, item, owner));
            default:
                findings.Error(FindingCodes.UnsupportedMember, position, $"{owner} is {Unsupported(member)}, which the language does not write");
                return false;
        }
    }

    private static string Unsupported(CatalogMember member) => member.Kind switch
    {
        MemberKind.Bag => "a bag (SyncBag, keyed by the engine's own ids)",
        MemberKind.Struct => "a synchronized element of its own kind (SyncTime, SyncVar or a link target)",
        _ => $"a {member.Kind.ToString().ToLowerInvariant()} member",
    };

    private IReadOnlyList<Expression>? Items(Expression value, string owner, SourcePosition position, string expected)
    {
        if (value is ListExpression list)
            return list.Items;
        findings.Error(FindingCodes.MemberKind, position, $"{owner} is {expected}");
        return null;
    }

    private bool CheckDriveValue(CatalogMember member, Expression value, string owner, SourcePosition position)
    {
        if (value is LiteralExpression { Kind: LiteralKind.Null })
            return true;
        if (value is not ReferenceExpression { Members.Count: > 0 } driven)
        {
            findings.Error(FindingCodes.MemberKind, position, $"{owner} drives a field and takes @id.Member");
            return false;
        }

        if (Resolve(driven) is not { } resolvedDrive)
            return false;
        CheckReferenceTarget(driven, resolvedDrive, member.Type is null ? member.Target! : $"IField<{member.Type}>", owner);
        RecordDrive(driven, position);
        return true;
    }

    private bool CheckTypeValue(Expression value, string owner)
    {
        if (value is LiteralExpression { Kind: LiteralKind.Null })
            return true;
        if (value is not TypeOfExpression typeOf)
        {
            findings.Error(FindingCodes.MemberKind, value.Position, $"{owner} holds a type and takes typeof(Type) or null");
            return false;
        }

        var text = TypeText.Format(typeOf.Type);
        if (ValueShapes.IsKnownType(text, catalog) || catalog.FindComponent(typeOf.Type.Name, typeOf.Type.Arguments.Count) is not null
            || catalog.FindNode(typeOf.Type.Name, typeOf.Type.Arguments.Count) is not null)
            return true;
        findings.Error(FindingCodes.UnknownType, typeOf.Position, $"{text} is not a type the catalog knows{Checker.Suggest(typeOf.Type.Name, catalog.Types.Keys)}");
        return false;
    }

    /// <summary>SyncLinear and SyncCurve save keyframes as key(time, value) or key(time, value, leftTangent, rightTangent)</summary>
    private bool CheckArray(CatalogMember member, Expression value, string owner, SourcePosition position)
    {
        if (Items(value, owner, position, "an array and takes [a, b, ...]") is not { } items)
            return false;
        var (name, arguments) = TypeText.Split(member.Type!);
        var parts = name switch
        {
            LinearKey when arguments.Count == 1 => 2,
            CurveKey when arguments.Count == 1 => 4,
            _ => 0,
        };
        if (ValueShapes.EncodableElements.TryGetValue(member.Type!, out var elementParts))
            return CheckEncodableElements(member.Type!, elementParts, items, owner);
        if (parts == 0)
        {
            if (ValueShapes.IsValueTypeName(member.Type!, catalog))
                return items.All(item => CheckValue(item, member.Type!, owner));
            findings.Error(FindingCodes.UnsupportedMember, position, $"{owner} is an array of {member.Type}, which the language does not write");
            return false;
        }

        var keyType = arguments[0];
        var passed = true;
        foreach (var item in items)
        {
            if (item is not CallExpression { Type.Name: KeyConstructor, Type.Arguments.Count: 0 } key || key.Arguments.Count != parts || key.Arguments.Any(argument => argument.Name is not null))
            {
                var form = parts == 2 ? "key(time, value)" : "key(time, value, leftTangent, rightTangent)";
                findings.Error(FindingCodes.ValueShape, item.Position, $"{owner} holds {member.Type} keyframes, each written {form}");
                passed = false;
                continue;
            }

            passed &= CheckValue(key.Arguments[0].Value, "float", owner + " time");
            for (var index = 1; index < parts; index++)
                passed &= CheckValue(key.Arguments[index].Value, keyType, owner);
        }

        return passed;
    }

    private bool CheckEncodableElements(string type, IReadOnlyList<(string Name, string Type)> parts, IReadOnlyList<Expression> items, string owner)
    {
        var passed = true;
        foreach (var item in items)
        {
            if (item is not CallExpression { Type.Arguments.Count: 0 } call || call.Type.Name != type || call.Arguments.Count != parts.Count
                || call.Arguments.Any(argument => argument.Name is not null))
            {
                findings.Error(FindingCodes.ValueShape, item.Position,
                    $"{owner} holds {type} elements, each written {type}({string.Join(", ", parts.Select(part => part.Name.ToLowerInvariant()))})");
                passed = false;
                continue;
            }

            for (var index = 0; index < parts.Count; index++)
                passed &= CheckValue(call.Arguments[index].Value, parts[index].Type, $"{owner} {parts[index].Name}");
        }

        return passed;
    }

    private bool CheckStruct(CatalogMember member, Expression value, string owner, SourcePosition position)
    {
        if (value is not BlockExpression block || block.Entries.Any(entry => !entry.IsAssignment))
        {
            findings.Error(FindingCodes.MemberKind, position, $"{owner} is a structure and takes {{ Member = value; ... }}");
            return false;
        }

        if (catalog.SyncObjectMembers(member.Type!) is not { } members)
        {
            findings.Error(FindingCodes.UnsupportedMember, position, $"{owner} is a {member.Type}, a structure the catalog does not describe");
            return false;
        }

        var passed = true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries)
        {
            var name = ((NameExpression)entry.Key).Name;
            if (!members.TryGetValue(name, out var inner))
            {
                findings.Error(FindingCodes.UnknownMember, entry.Position, $"{owner} has no member '{name}'{Checker.Suggest(name, members.Keys)}");
                passed = false;
            }
            else if (!seen.Add(name))
            {
                findings.Error(FindingCodes.DuplicateId, entry.Position, $"{owner}.{name} is set twice");
                passed = false;
            }
            else
            {
                passed &= CheckMemberValue(inner, entry.Value, $"{owner}.{name}", entry.Position);
            }
        }

        return passed;
    }

    /// <summary>SyncDictionary.InternalSave keys each element by Coder&lt;K&gt;.EncodeToString, so a key is a value of the key type.</summary>
    private bool CheckDictionary(CatalogMember member, Expression value, string owner, SourcePosition position)
    {
        if (value is not BlockExpression block || block.Entries.Any(entry => entry.IsAssignment))
        {
            findings.Error(FindingCodes.MemberKind, position, $"{owner} is a dictionary and takes {{ key: value, ... }}");
            return false;
        }

        var passed = true;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries)
        {
            if (member.KeyType is not null && !CheckValue(entry.Key, member.KeyType, owner + " key"))
            {
                passed = false;
                continue;
            }

            var keyText = entry.Key is NameExpression name ? name.Name : (entry.Key as LiteralExpression)?.Value?.ToString() ?? "";
            if (!keys.Add(keyText))
            {
                findings.Error(FindingCodes.DuplicateId, entry.Position, $"{owner} has the key {keyText} twice");
                passed = false;
                continue;
            }

            passed &= CheckMemberValue(member.Value!, entry.Value, $"{owner}[{keyText}]", entry.Position);
        }

        return passed;
    }

    /// <summary>A delegate names a [SyncMethod] of a component of the object, whose parameters are the delegate's.</summary>
    private bool CheckDelegate(CatalogMember member, Expression value, string owner)
    {
        if (value is LiteralExpression { Kind: LiteralKind.Null })
            return true;
        if (value is not ReferenceExpression { Members.Count: 1 } reference)
        {
            findings.Error(FindingCodes.MemberKind, value.Position, $"{owner} is a delegate and takes @id.Method or null");
            return false;
        }

        if (Resolve(reference with { Members = [] }) is not { } resolved)
            return false;
        var binding = resolved.Element switch
        {
            ComponentElement component => component.Component.Binding,
            ExternalElement external => external.Binding,
            _ => null,
        };
        var method = reference.Members[0];
        if (binding is null)
        {
            if (resolved.Element is ComponentElement or ExternalElement { IsSlot: false })
                return true;
            findings.Error(FindingCodes.DelegateTarget, value.Position, $"{owner} names {reference}, and a delegate calls a method of a component");
            return false;
        }

        var methods = binding.Definition.Methods;
        if (methods is null || !methods.TryGetValue(method, out var signatures))
        {
            var known = methods?.Keys ?? [];
            findings.Error(FindingCodes.DelegateTarget, value.Position, $"{binding.DisplayName} has no method '{method}' a delegate can call{Checker.Suggest(method, known)}");
            return false;
        }

        if (member.Signature is null || signatures.Select(binding.Substitute).Contains(member.Signature))
            return true;
        findings.Error(FindingCodes.DelegateTarget, value.Position,
            $"{owner} is a {member.Type} {member.Signature}, and {binding.DisplayName}.{method} is {string.Join(" or ", signatures.Select(binding.Substitute))}");
        return false;
    }
}
