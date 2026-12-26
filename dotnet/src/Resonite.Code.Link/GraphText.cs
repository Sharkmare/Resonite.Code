using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Resonite.Code.Catalogs;

namespace Resonite.Code.Link;

public sealed record GraphNode(CatalogNode Definition, string SlotName, IReadOnlyList<string> TypeArguments);

public sealed partial class GraphText
{
    private const string RelayInput = "Input";
    private const string WholeOutput = "*";
    private static readonly string[] ValueRelays = ["ValueRelay", "ObjectRelay"];
    private static readonly string[] ImpulseRelays = ["CallRelay", "AsyncCallRelay", "ContinuationRelay"];
    private static readonly string[] SuccessOutputs = ["OnSuccess", "OnWritten"];
    private static readonly string[] DynamicReads = ["DynamicVariableValueInput", "DynamicVariableObjectInput"];
    private static readonly string[] DynamicWrites = ["WriteDynamicValueVariable", "WriteDynamicObjectVariable"];
    private static readonly string[] FieldSources = ["ValueSource", "ObjectValueSource", "ReferenceSource"];
    private static readonly string[] Constants = ["ValueInput", "ValueObjectInput"];
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "when", "let", "drive", "graph", "runs", "in", "out", "if", "else", "fire", "emit", "via", "as", "true", "false", "null", "typeof", "euler",
        "module", "slot", "object", "var", "space", "unwired",
    };

    private sealed record Wire(string Source, string? Output);

    private sealed record Fire(string Port, string Target, string? Operation);

    private readonly GraphShape _shape;
    private readonly IReadOnlyDictionary<string, GraphNode> _graphNodes;
    private readonly Func<JsonObject, string?> _literalText;
    private readonly Dictionary<string, ShapeNode> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Wire>> _inputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Fire>> _fires = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _readers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _firedBy = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Node, string Port), string> _companionDrives = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _folded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _emitted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _defined = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedNames = new(StringComparer.Ordinal);
    private readonly List<string> _lines = [];

    private GraphText(GraphShape shape, IReadOnlyDictionary<string, GraphNode> nodes, Func<JsonObject, string?> literalText)
    {
        _shape = shape;
        _graphNodes = nodes;
        _literalText = literalText;
    }

    /// <summary>Returns the lines inside a graph block, so the caller writes its header.</summary>
    public static IReadOnlyList<string> Write(GraphShape shape, IReadOnlyDictionary<string, GraphNode> nodes, Func<JsonObject, string?> literalText)
    {
        var text = new GraphText(shape, nodes, literalText);
        text.Prepare();
        text.WriteItems();
        return text._lines;
    }

    private CatalogNode Definition(string key) => _graphNodes[key].Definition;

    private void Prepare()
    {
        var shape = _shape;
        foreach (var node in shape.Nodes)
            _nodes[node.Key] = node;

        foreach (var node in shape.Nodes.Where(node => ValueRelays.Contains(node.Family) && shape.Reads.Any(read => read.Target == node.Key && read.Port == RelayInput)))
            _folded.Add(node.Key);
        foreach (var node in shape.Nodes.Where(node => ImpulseRelays.Contains(node.Family) && shape.Impulses.Any(impulse => impulse.Source == node.Key)))
            _folded.Add(node.Key);

        foreach (var node in shape.Nodes.Where(node => !_folded.Contains(node.Key)))
        {
            _inputs[node.Key] = new Dictionary<string, Wire>(StringComparer.Ordinal);
            _fires[node.Key] = [];
        }

        foreach (var read in shape.Reads.Where(read => !_folded.Contains(read.Target)))
        {
            var (source, output) = ThroughValueRelays(read.Source, read.Output);
            _inputs[read.Target][read.Port] = new Wire(source, output);
            _readers[source] = _readers.GetValueOrDefault(source) + 1;
        }

        foreach (var node in shape.Nodes.Where(node => !_folded.Contains(node.Key)))
        {
            var order = Definition(node.Key).ImpulseOutputs;
            foreach (var impulse in shape.Impulses.Where(impulse => impulse.Source == node.Key).OrderBy(impulse => IndexOf(order, impulse.Port)))
            {
                var (target, operation) = ThroughImpulseRelays(impulse.Target, impulse.Operation);
                _fires[node.Key].Add(new Fire(impulse.Port, target, operation));
                _firedBy[target] = _firedBy.GetValueOrDefault(target) + 1;
            }
        }

        foreach (var node in shape.Nodes.Where(node => node.DrivesCompanion is not null && !_folded.Contains(node.Key)))
            _companionDrives[(node.DrivesCompanion!.Value.Node, node.DrivesCompanion.Value.Port)] = node.Key;
    }

    private static int IndexOf(IReadOnlyList<string> order, string port)
    {
        for (var index = 0; index < order.Count; index++)
            if (order[index] == port)
                return index;
        return order.Count;
    }

    private (string Source, string? Output) ThroughValueRelays(string source, string? output)
    {
        while (_folded.Contains(source) && ValueRelays.Contains(_nodes[source].Family))
        {
            var input = _shape.Reads.First(read => read.Target == source && read.Port == RelayInput);
            (source, output) = (input.Source, input.Output);
        }

        return (source, output);
    }

    private (string Target, string? Operation) ThroughImpulseRelays(string target, string? operation)
    {
        while (_folded.Contains(target) && ImpulseRelays.Contains(_nodes[target].Family))
        {
            var next = _shape.Impulses.First(impulse => impulse.Source == target);
            (target, operation) = (next.Target, next.Operation);
        }

        return (target, operation);
    }

    private IEnumerable<ShapeNode> RealNodes => _shape.Nodes.Where(node => !_folded.Contains(node.Key));

    private bool IsDrive(string key) => _nodes[key].DriveTarget is not null || _nodes[key].DrivesCompanion is not null;

    private bool IsEntry(string key) => _fires[key].Count > 0 && _firedBy.GetValueOrDefault(key) == 0 && !IsDrive(key);

    private bool IsStep(string key) => _firedBy.GetValueOrDefault(key) > 0;

    private bool Named(string key)
    {
        if (IsDrive(key))
            return false;
        var readers = _readers.GetValueOrDefault(key);
        if (readers >= 2 || _firedBy.GetValueOrDefault(key) >= 2)
            return true;
        if (readers == 1 && (IsStep(key) || IsEntry(key)))
            return true;
        if (IsEntry(key) && _fires[key].Count >= 2)
            return true;
        return readers == 0 && !IsStep(key) && !IsEntry(key);
    }

    private string NameOf(string key)
    {
        if (_names.TryGetValue(key, out var known))
            return known;
        var slotName = _graphNodes[key].SlotName;
        var candidate = slotName;
        if (!IdentifierPattern().IsMatch(candidate) || Reserved.Contains(candidate) || candidate == _nodes[key].Family || _usedNames.Contains(candidate))
        {
            var number = _names.Count + 1;
            do
                candidate = $"n{number++}";
            while (_usedNames.Contains(candidate));
        }

        _usedNames.Add(candidate);
        return _names[key] = candidate;
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierPattern();

    private static string Indent(int depth) => new(' ', depth * 2);

    private void WriteItems()
    {
        foreach (var node in RealNodes.Where(node => Named(node.Key) && !IsStep(node.Key)))
            DefineLet(node.Key);
        foreach (var node in RealNodes.Where(node => IsEntry(node.Key)))
        {
            var entry = Named(node.Key) ? NameOf(node.Key) : Call(node.Key);
            _emitted.Add(node.Key);
            foreach (var fire in _fires[node.Key])
            {
                _lines.Add($"when {entry}.{fire.Port} {{");
                Step(fire.Target, fire.Operation, 1);
                _lines.Add("}");
            }
        }

        foreach (var node in RealNodes.Where(node => node.DriveTarget is not null))
        {
            var input = _inputs[node.Key].Values.FirstOrDefault();
            var port = _inputs[node.Key].Keys.FirstOrDefault() ?? "Value";
            _lines.Add($"drive {node.DriveTarget} = {(input is null ? "null" : Expr(input.Source, input.Output, PortType(node.Key, port)))}");
        }

        foreach (var node in RealNodes.Where(node => IsStep(node.Key) && !_emitted.Contains(node.Key)))
            _lines.Add($"// {node.Type}: not reached from any event, so not written");
    }

    private void DefineLet(string key)
    {
        if (!_defined.Add(key))
            return;
        foreach (var wire in _inputs[key].Values.Where(wire => Named(wire.Source) && !IsStep(wire.Source)))
            DefineLet(wire.Source);
        foreach (var drive in _companionDrives.Where(pair => pair.Key.Node == key).Select(pair => _inputs[pair.Value].Values.FirstOrDefault()).OfType<Wire>()
                     .Where(wire => Named(wire.Source) && !IsStep(wire.Source)))
            DefineLet(drive.Source);
        _lines.Add($"let {NameOf(key)} = {Call(key)}");
        _emitted.Add(key);
    }

    private void Step(string key, string? via, int depth)
    {
        var viaText = via is null ? "" : " via " + via;
        if (_emitted.Contains(key))
        {
            _lines.Add($"{Indent(depth)}fire {NameOf(key)}{viaText}");
            return;
        }

        _emitted.Add(key);
        if (WriteSugar(key, via) is { } write)
        {
            _lines.Add(Indent(depth) + write.Text);
            if (write.Next is { } next)
                Step(next.Target, next.Operation, depth);
            return;
        }

        var head = Call(key) + viaText + (Named(key) ? " as " + NameOf(key) : "");
        var outputs = _fires[key];
        if (outputs.Count == 0)
        {
            _lines.Add(Indent(depth) + head);
            return;
        }

        _lines.Add(Indent(depth) + head + " {");
        foreach (var output in outputs)
        {
            _lines.Add($"{Indent(depth + 1)}{output.Port} {{");
            Step(output.Target, output.Operation, depth + 2);
            _lines.Add(Indent(depth + 1) + "}");
        }

        _lines.Add(Indent(depth) + "}");
    }

    // A dynamic variable write with a constant path that only continues is written $(path: T) := value.
    private (string Text, Fire? Next)? WriteSugar(string key, string? via)
    {
        var node = _nodes[key];
        if (via is not null || !DynamicWrites.Contains(node.Family) || Named(key) || node.Values.Count > 0)
            return null;
        var inputs = _inputs[key];
        if (inputs.Keys.Any(port => port is not ("Path" or "Value")) || !inputs.TryGetValue("Path", out var path) || !inputs.TryGetValue("Value", out var value))
            return null;
        if (ConstantString(path) is not { } variable)
            return null;
        var continuation = SuccessOutputs.FirstOrDefault(Definition(key).ImpulseOutputs.Contains);
        if (_fires[key].Any(fire => fire.Port != continuation))
            return null;
        var type = _graphNodes[key].TypeArguments[0];
        return ($"{VariableText(variable, type)} := {Expr(value.Source, value.Output, type)}", _fires[key].FirstOrDefault());
    }

    private string? ConstantString(Wire wire)
    {
        if (wire.Output is not null || Named(wire.Source) || _readers.GetValueOrDefault(wire.Source) != 1 || !Constants.Contains(_nodes[wire.Source].Family))
            return null;
        return _nodes[wire.Source].Values.GetValueOrDefault("Value") is ShapeLiteral { Field: { } field } && field["value"] is JsonValue text && text.TryGetValue<string>(out var path)
            ? path
            : null;
    }

    private static string VariableText(string path, string type) =>
        $"$({(PathPattern().IsMatch(path) ? path : "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"")}: {type})";

    [GeneratedRegex("^[A-Za-z0-9/._-]+$")]
    private static partial Regex PathPattern();

    private string PortType(string key, string port)
    {
        var definition = Definition(key);
        var arguments = _graphNodes[key].TypeArguments;
        var declared = definition.Inputs.GetValueOrDefault(port) ?? definition.References.GetValueOrDefault(port);
        return declared is null ? "" : TypeText.Substitute(declared, definition.TypeParameters, arguments);
    }

    private string Expr(string key, string? output, string? expectedType)
    {
        if (Named(key))
            return NameOf(key) + (output is null ? "" : "." + output);
        return Inline(key, output, expectedType);
    }

    private string Inline(string key, string? output, string? expectedType)
    {
        var node = _nodes[key];
        var family = node.Family;
        if (Constants.Contains(family) && output is null && node.Values.Count == 1 && node.Values["Value"] is ShapeLiteral literal && expectedType is not null
            && GraphShape.NormalType(expectedType) == GraphShape.NormalType(_graphNodes[key].TypeArguments[0]) && _literalText(literal.Field) is { } text)
            return text;
        if (DynamicReads.Contains(family) && output == "Value" && node.Values.Count == 1 && node.Values["VariableName"] is ShapeGlobal { Field: { } name }
            && name["value"] is JsonValue path && path.TryGetValue<string>(out var variable))
            return VariableText(variable, _graphNodes[key].TypeArguments[0]);
        if (FieldSources.Contains(family) && output is null && node.Values.Count == 1 && node.Values["Source"] is ShapeGlobal { ElementText: { } element })
            return element;
        return Call(key) + (output is null ? "" : "." + output);
    }

    private string Call(string key)
    {
        var node = _nodes[key];
        var definition = Definition(key);
        var arguments = new List<string>();
        var ports = definition.Inputs.Keys.Concat(definition.References.Keys).Concat(definition.Members.Keys.Where(name => !name.StartsWith('_')))
            .Concat(node.Values.Keys).Distinct(StringComparer.Ordinal).ToList();
        var runnerDriven = definition.Fires is { } fires && _companionDrives.ContainsKey((key, fires.Port));
        foreach (var port in ports)
        {
            if (_inputs[key].TryGetValue(port, out var wire))
            {
                arguments.Add($"{port} = {Expr(wire.Source, wire.Output, PortType(key, port))}");
                continue;
            }

            if (_companionDrives.TryGetValue((key, port), out var drive))
            {
                var driven = _inputs[drive].Values.FirstOrDefault();
                arguments.Add($"{port} = {(driven is null ? "null" : Expr(driven.Source, driven.Output, null))}");
                continue;
            }

            if (!node.Values.TryGetValue(port, out var value))
                continue;
            switch (value)
            {
                case ShapeGlobal { ElementText: { } element }:
                    arguments.Add($"{port} = {element}");
                    break;
                case ShapeGlobal { Field: { } field }:
                    if (!(runnerDriven && port == "SkipIfNull" && field["value"] is JsonValue flag && flag.TryGetValue<bool>(out var on) && on))
                        AddLiteral(arguments, node.Type, port, field);
                    break;
                case ShapeGlobal:
                    arguments.Add($"{port} = null");
                    break;
                case ShapeElement element:
                    arguments.Add($"{port} = {element.Text}");
                    break;
                case ShapeLiteral literal:
                    AddLiteral(arguments, node.Type, port, literal.Field);
                    break;
            }
        }

        return $"{node.Type.Replace(",", ", ", StringComparison.Ordinal)}({string.Join(", ", arguments)})";
    }

    private void AddLiteral(List<string> arguments, string nodeType, string port, JsonObject field)
    {
        if (_literalText(field) is { } text)
            arguments.Add($"{port} = {text}");
        else
            _lines.Add($"// {nodeType}.{port}: not written by version 1, so it is left at its default");
    }
}
