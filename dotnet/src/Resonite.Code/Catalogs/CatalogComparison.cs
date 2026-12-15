namespace Resonite.Code.Catalogs;

/// <summary>Holds a partial catalog, such as the test catalog, to one generated from the same engine build, entry by entry.</summary>
public static class CatalogComparison
{
    public static IReadOnlyList<string> Differences(Catalog partial, Catalog full)
    {
        var differences = new List<string>();
        if (partial.EngineVersion != full.EngineVersion)
            differences.Add($"engineVersion: {partial.EngineVersion} against {full.EngineVersion}");

        foreach (var (name, type) in partial.Types)
        {
            if (!full.Types.TryGetValue(name, out var other))
            {
                differences.Add($"type {name}: not in the engine");
                continue;
            }

            Same(differences, $"type {name} kind", type.Kind, other.Kind);
            Same(differences, $"type {name} encoded", type.Encoded, other.Encoded);
            Same(differences, $"type {name} values", string.Join(",", type.Values), string.Join(",", other.Values));
            Same(differences, $"type {name} flags", type.Flags, other.Flags);
        }

        foreach (var (key, component) in partial.Components)
        {
            if (!full.Components.TryGetValue(key, out var other))
            {
                differences.Add($"component {key}: not in the engine");
                continue;
            }

            Same(differences, $"component {key} encoded", component.Encoded, other.Encoded);
            Same(differences, $"component {key} version", component.Version, other.Version);
            Same(differences, $"component {key} typeConstraints", Constraints(component.TypeConstraints), Constraints(other.TypeConstraints));
            Same(differences, $"component {key} validTypes", string.Join(",", component.ValidTypes ?? []), string.Join(",", other.ValidTypes ?? []));
            Same(differences, $"component {key} validWhen", component.ValidWhen ?? "", other.ValidWhen ?? "");
            Same(differences, $"component {key} attaches", Attaches(component), Attaches(other));
            foreach (var implemented in component.Implements.Where(implemented => !other.Implements.Contains(implemented)))
                differences.Add($"component {key} implements {implemented}: the engine's does not");
            foreach (var (name, member) in component.Members)
            {
                if (!other.Members.TryGetValue(name, out var otherMember))
                {
                    differences.Add($"component {key} member {name}: not in the engine");
                    continue;
                }

                Same(differences, $"component {key} member {name}", Describe(member), Describe(otherMember));
            }

            if (component.Complete)
                foreach (var name in other.Members.Keys.Where(name => !component.Members.ContainsKey(name)))
                    differences.Add($"component {key} is marked complete and lacks member {name}");
            foreach (var (method, signatures) in component.Methods ?? new Dictionary<string, IReadOnlyList<string>>())
                Same(differences, $"component {key} method {method}", string.Join(" | ", signatures),
                    other.Methods?.TryGetValue(method, out var engineSignatures) == true ? string.Join(" | ", engineSignatures) : "none");
        }

        foreach (var (key, syncObject) in partial.SyncObjects)
        {
            if (!full.SyncObjects.TryGetValue(key, out var other))
            {
                differences.Add($"syncObject {key}: not in the engine");
                continue;
            }

            Same(differences, $"syncObject {key} typeParameters", string.Join(",", syncObject.TypeParameters), string.Join(",", other.TypeParameters));
            foreach (var (name, member) in syncObject.Members)
                Same(differences, $"syncObject {key} member {name}", Describe(member),
                    other.Members.TryGetValue(name, out var otherMember) ? Describe(otherMember) : "none");
        }

        foreach (var (key, node) in partial.Nodes)
        {
            if (!full.Nodes.TryGetValue(key, out var other))
            {
                differences.Add($"node {key}: not in the engine");
                continue;
            }

            if (node.Encoded.Length > 0)
                Same(differences, $"node {key} encoded", node.Encoded, other.Encoded);
            ComparePorts(differences, $"node {key} input", node.Inputs, other.Inputs);
            ComparePorts(differences, $"node {key} reference", node.References, other.References);
            Same(differences, $"node {key} globals", string.Join(",", node.Globals), string.Join(",", other.Globals));
            ComparePorts(differences, $"node {key} output", node.Outputs, other.Outputs);
            Same(differences, $"node {key} operations", string.Join(",", node.Operations), string.Join(",", other.Operations));
            Same(differences, $"node {key} impulseOutputs", string.Join(",", node.ImpulseOutputs), string.Join(",", other.ImpulseOutputs));
            Same(differences, $"node {key} fires", node.Fires?.ToString() ?? "", other.Fires?.ToString() ?? "");
            Same(differences, $"node {key} variable", node.IsVariable, other.IsVariable);
            Same(differences, $"node {key} overload", node.Overload ?? "", other.Overload ?? "");
            Same(differences, $"node {key} validTypes", string.Join(",", node.ValidTypes ?? []), string.Join(",", other.ValidTypes ?? []));
            Same(differences, $"node {key} typeConstraints", Constraints(node.TypeConstraints), Constraints(other.TypeConstraints));
            Same(differences, $"node {key} validWhen", node.ValidWhen ?? "", other.ValidWhen ?? "");
        }

        return differences;
    }

    private static string Constraints(IReadOnlyDictionary<string, string>? constraints) =>
        string.Join(",", (constraints ?? new Dictionary<string, string>()).Select(pair => $"{pair.Key}:{pair.Value}"));

    private static string Describe(CatalogMember member) =>
        $"{member.Kind} type={member.Type ?? "-"} target={member.Target ?? "-"} key={member.KeyType ?? "-"} signature={member.Signature ?? "-"}"
        + (member.Value is { } value ? $" value=({Describe(value)})" : "");

    private static void ComparePorts(List<string> differences, string label, IReadOnlyDictionary<string, string> partial, IReadOnlyDictionary<string, string> full)
    {
        foreach (var (name, type) in partial)
        {
            if (!full.TryGetValue(name, out var other))
                differences.Add($"{label} {name}: not in the engine");
            else
                Same(differences, $"{label} {name}", type, other);
        }
    }

    private static void Same<T>(List<string> differences, string label, T partial, T full)
    {
        if (!EqualityComparer<T>.Default.Equals(partial, full))
            differences.Add($"{label}: {partial} against the engine's {full}");
    }

    private static string Attaches(CatalogComponent component) =>
        string.Join(", ", (component.Attaches ?? []).Select(attached => $"{attached.Component} {attached.When}"));
}
