using Resonite.Code.Catalogs;
using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

public sealed record SignatureParameter(string Name, string Type);

/// <summary>A call's label and ports, with Active the index of the port being written.</summary>
public sealed record Signature(string Label, IReadOnlyList<SignatureParameter> Parameters, int Active)
{
    /// <summary>Each parameter's place in the label, as LSP's half-open offsets.</summary>
    public IEnumerable<(int Start, int End)> ParameterOffsets()
    {
        var at = Label.IndexOf('(') + 1;
        foreach (var parameter in Parameters)
        {
            var text = $"{parameter.Name}: {parameter.Type}";
            var start = Label.IndexOf(text, at, StringComparison.Ordinal);
            yield return (start, start + text.Length);
            at = start + text.Length;
        }
    }
}

/// <summary>The call a place is inside, as written so far.</summary>
public sealed record CallPlace(string Type, int TypeArgumentCount, IReadOnlyList<string> TypeArguments, string? ArgumentName, string Typed, IReadOnlySet<string> Used);

public static class SignatureHelp
{
    private sealed class OpenGroup(string? type, int argumentCount, IReadOnlyList<string> typeArguments)
    {
        public string? Type { get; } = type;

        public int ArgumentCount { get; } = argumentCount;

        public IReadOnlyList<string> TypeArguments { get; } = typeArguments;

        public List<List<Token>> Arguments { get; } = [[]];
    }

    // Line and column count from 1.
    public static CallPlace? At(string text, int line, int column)
    {
        var before = new SourceText(text).Offset(line, column);
        var tokens = new SourceText(text[..before]).Tokens;
        var groups = new Stack<OpenGroup>();
        var statement = new List<Token>();
        foreach (var token in tokens)
        {
            if (groups.Count == 0 && (token.Kind == TokenKind.LineEnd || token.IsSymbol("{") || token.IsSymbol("}")))
            {
                statement.Clear();
                continue;
            }

            if (token.IsSymbol("(") || token.IsSymbol("["))
            {
                var (type, count, arguments) = token.IsSymbol("(") ? CallBefore(statement) : (null, 0, []);
                groups.Push(new OpenGroup(type, count, arguments));
                statement.Add(token);
                continue;
            }

            if (token.IsSymbol(")") || token.IsSymbol("]"))
            {
                if (groups.Count > 0)
                    groups.Pop();
                statement.Add(token);
                if (groups.Count > 0)
                    groups.Peek().Arguments[^1].Add(token);
                continue;
            }

            if (token.IsSymbol(",") && groups.Count > 0)
            {
                groups.Peek().Arguments.Add([]);
                statement.Add(token);
                continue;
            }

            statement.Add(token);
            if (groups.Count > 0)
                groups.Peek().Arguments[^1].Add(token);
        }

        if (groups.Count == 0 || groups.Peek().Type is not { } call)
            return null;
        var group = groups.Peek();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in group.Arguments.Take(group.Arguments.Count - 1))
            if (argument.Count >= 2 && argument[0].Kind == TokenKind.Identifier && argument[1].IsSymbol("="))
                used.Add(argument[0].Text);
        var current = group.Arguments[^1];
        string? name = current.Count >= 2 && current[0].Kind == TokenKind.Identifier && current[1].IsSymbol("=") ? current[0].Text : null;
        var typed = name is null && current.Count == 1 && current[0].Kind == TokenKind.Identifier && before > 0 && Lexer.IsIdentifierPart(text[before - 1])
            ? current[0].Text
            : "";
        return new CallPlace(call, group.ArgumentCount, group.TypeArguments, name, typed, used);
    }

    // A node's signature comes from the catalog, a module's from the open documents.
    public static Signature? For(CallPlace place, Catalog? catalog, IEnumerable<ModuleInfo> modules)
    {
        List<SignatureParameter> parameters;
        string label;
        if (place.TypeArgumentCount == 0 && modules.FirstOrDefault(module => module.Name == place.Type) is { } module)
        {
            parameters = module.Inputs.Where(input => input.Type is not null).Select(input => new SignatureParameter(input.Name, input.Type!)).ToList();
            label = place.Type;
        }
        else if (catalog?.FindNode(place.Type, place.TypeArgumentCount) is { } node)
        {
            var bound = place.TypeArguments.Count == node.TypeParameters.Count ? place.TypeArguments : node.TypeParameters;
            parameters = node.Inputs.Concat(node.References)
                .Select(port => new SignatureParameter(port.Key, TypeText.Substitute(port.Value, node.TypeParameters, bound.ToList())))
                .ToList();
            label = place.TypeArgumentCount == 0 ? place.Type : $"{place.Type}<{string.Join(", ", bound)}>";
        }
        else
            return null;

        label += "(" + string.Join(", ", parameters.Select(parameter => $"{parameter.Name}: {parameter.Type}")) + ")";
        var named = parameters.FindIndex(parameter => parameter.Name == place.ArgumentName);
        var prefixed = place.Typed.Length > 0 ? parameters.FindIndex(parameter => parameter.Name.StartsWith(place.Typed, StringComparison.Ordinal)) : -1;
        var unused = parameters.FindIndex(parameter => !place.Used.Contains(parameter.Name));
        var active = named >= 0 ? named : prefixed >= 0 ? prefixed : Math.Max(0, unused);
        return new Signature(label, parameters, active);
    }

    private static (string? Type, int Count, IReadOnlyList<string> Arguments) CallBefore(List<Token> statement)
    {
        if (statement.Count == 0)
            return (null, 0, []);
        if (statement[^1].Kind == TokenKind.Identifier)
            return (statement[^1].Text, 0, []);
        if (!statement[^1].IsSymbol(">"))
            return (null, 0, []);
        var depth = 0;
        for (var index = statement.Count - 1; index >= 0; index--)
        {
            if (statement[index].IsSymbol(">"))
                depth++;
            else if (statement[index].IsSymbol("<") && --depth == 0)
            {
                if (index == 0 || statement[index - 1].Kind != TokenKind.Identifier)
                    return (null, 0, []);
                var arguments = TopLevelArguments(statement, index, statement.Count - 1);
                return (statement[index - 1].Text, arguments.Count, arguments);
            }
        }

        return (null, 0, []);
    }

    private static List<string> TopLevelArguments(List<Token> statement, int open, int close)
    {
        var arguments = new List<string>();
        var current = new System.Text.StringBuilder();
        var depth = 0;
        for (var index = open + 1; index < close; index++)
        {
            var token = statement[index];
            if (token.IsSymbol("<"))
                depth++;
            else if (token.IsSymbol(">"))
                depth--;
            if (depth == 0 && token.IsSymbol(","))
            {
                arguments.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(token.IsSymbol(",") ? ", " : token.Text);
        }

        arguments.Add(current.ToString());
        return arguments;
    }
}
