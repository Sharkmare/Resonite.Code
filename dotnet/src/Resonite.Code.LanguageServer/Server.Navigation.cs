using System.Text.Json.Nodes;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

public sealed partial class Server
{
    private const int RequestFailed = -32803;
    private const string DefaultBackground = "#1e1e1e";

    // The legend of the semantic tokens, in SemanticKind order.
    private static readonly string[] SemanticLegend =
        ["namespace", "type", "function", "parameter", "variable", "property", "enumMember", "keyword", "string", "number", "operator", "comment"];

    private readonly Dictionary<string, DocumentIndex> indexes = new(StringComparer.Ordinal);

    private DocumentIndex IndexOf(string uri)
    {
        if (!indexes.TryGetValue(uri, out var index))
        {
            index = new DocumentIndex(documents.GetValueOrDefault(uri, ""));
            indexes[uri] = index;
        }

        return index;
    }

    private static void AddNavigationCapabilities(JsonObject capabilities)
    {
        capabilities["signatureHelpProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray("(", ","), ["retriggerCharacters"] = new JsonArray(",") };
        capabilities["definitionProvider"] = true;
        capabilities["referencesProvider"] = true;
        capabilities["renameProvider"] = new JsonObject { ["prepareProvider"] = true };
        capabilities["documentSymbolProvider"] = true;
        capabilities["foldingRangeProvider"] = true;
        capabilities["codeActionProvider"] = new JsonObject { ["codeActionKinds"] = new JsonArray("quickfix") };
        capabilities["semanticTokensProvider"] = new JsonObject
        {
            ["legend"] = new JsonObject
            {
                ["tokenTypes"] = new JsonArray(SemanticLegend.Select(name => (JsonNode)name).ToArray()),
                ["tokenModifiers"] = new JsonArray("declaration"),
            },
            ["full"] = true,
        };
        capabilities["experimental"] = new JsonObject { ["typeColorsProvider"] = true };
    }

    private JsonNode? Navigation(string method, JsonObject parameters) => method switch
    {
        "textDocument/documentSymbol" => DocumentSymbols(parameters),
        "textDocument/foldingRange" => FoldingRanges(parameters),
        "textDocument/definition" => Definition(parameters),
        "textDocument/references" => References(parameters),
        "textDocument/prepareRename" => PrepareRename(parameters),
        "textDocument/rename" => Rename(parameters),
        "textDocument/signatureHelp" => SignatureAt(parameters),
        "textDocument/codeAction" => CodeActions(parameters),
        "textDocument/semanticTokens/full" => SemanticTokens(parameters),
        "resoniteCode/typeColors" => TypeColorSpans(parameters),
        _ => throw new RequestError(MethodNotFound, $"{method} is not supported"),
    };

    private static bool IsNavigation(string method) => method is "textDocument/documentSymbol" or "textDocument/foldingRange" or "textDocument/definition"
        or "textDocument/references" or "textDocument/prepareRename" or "textDocument/rename" or "textDocument/signatureHelp"
        or "textDocument/codeAction" or "textDocument/semanticTokens/full" or "resoniteCode/typeColors";

    private JsonArray DocumentSymbols(JsonObject parameters)
    {
        var index = IndexOf(Uri(parameters, "textDocument"));
        return new JsonArray(index.Outline.Select(symbol => (JsonNode)Symbol(symbol)).ToArray());
    }

    private static JsonObject Symbol(OutlineSymbol symbol)
    {
        var item = new JsonObject
        {
            ["name"] = symbol.Name.Length == 0 ? "(unnamed)" : symbol.Name,
            ["kind"] = (int)symbol.Kind,
            ["range"] = Range(symbol.Start, symbol.End),
            ["selectionRange"] = Range(symbol.Selection),
            ["children"] = new JsonArray(symbol.Children.Select(child => (JsonNode)Symbol(child)).ToArray()),
        };
        if (symbol.Detail is not null)
            item["detail"] = symbol.Detail;
        return item;
    }

    private JsonArray FoldingRanges(JsonObject parameters)
    {
        var index = IndexOf(Uri(parameters, "textDocument"));
        var ranges = new JsonArray();
        foreach (var fold in index.Folds.Distinct().OrderBy(fold => fold.StartLine).ThenBy(fold => fold.EndLine))
        {
            var range = new JsonObject { ["startLine"] = fold.StartLine - 1, ["endLine"] = fold.EndLine - 1 };
            if (fold.IsComment)
                range["kind"] = "comment";
            ranges.Add(range);
        }

        return ranges;
    }

    /// <summary>A symbol as the open documents know it: one that is not shared carries the document it belongs to.</summary>
    private sealed record PlacedSymbol(string? Uri, NameSymbol Symbol);

    private sealed record Occurrence(string Uri, NameOccurrence Name);

    private IEnumerable<Occurrence> AllOccurrences()
    {
        var moduleNames = documents.Keys.SelectMany(uri => IndexOf(uri).Modules).Select(module => module.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var uri in documents.Keys)
        {
            var index = IndexOf(uri);
            foreach (var name in index.Names)
                yield return new Occurrence(uri, name);
            foreach (var use in index.ModuleUses)
            {
                if (!moduleNames.Contains(use.Module))
                    continue;
                if (use.Port is null)
                    yield return new Occurrence(uri, new NameOccurrence(new NameSymbol(NameKind.Module, "module", use.Module), use.Span, false));
                else
                {
                    var port = new NameSymbol(NameKind.GraphName, NameSymbol.ModuleScopePrefix + use.Module, use.Port);
                    if (documents.Keys.Any(other => IndexOf(other).Declares(port)))
                        yield return new Occurrence(uri, new NameOccurrence(port, use.Span, false));
                }
            }
        }
    }

    private static PlacedSymbol Place(Occurrence occurrence) =>
        new(occurrence.Name.Symbol.SharedAcrossDocuments ? null : occurrence.Uri, occurrence.Name.Symbol);

    private (Occurrence At, List<Occurrence> All)? NameAt(JsonObject parameters)
    {
        var uri = Uri(parameters, "textDocument");
        var (_, line, column) = Place(parameters);
        var all = AllOccurrences().ToList();
        var at = all.FirstOrDefault(occurrence => occurrence.Uri == uri && occurrence.Name.Span.Contains(line, column));
        if (at is null)
            return null;
        var placed = Place(at);
        return (at, all.Where(occurrence => Place(occurrence) == placed).ToList());
    }

    private JsonArray? Definition(JsonObject parameters)
    {
        if (NameAt(parameters) is not { } found)
            return null;
        var declarations = found.All.Where(occurrence => occurrence.Name.IsDeclaration).ToList();
        return declarations.Count == 0 ? null : new JsonArray(declarations.Select(occurrence => (JsonNode)Location(occurrence)).ToArray());
    }

    private JsonArray References(JsonObject parameters)
    {
        if (NameAt(parameters) is not { } found)
            return [];
        var includeDeclaration = parameters["context"]?["includeDeclaration"]?.GetValue<bool>() ?? true;
        return new JsonArray(found.All.Where(occurrence => includeDeclaration || !occurrence.Name.IsDeclaration)
            .Select(occurrence => (JsonNode)Location(occurrence)).ToArray());
    }

    private JsonObject? PrepareRename(JsonObject parameters)
    {
        if (NameAt(parameters) is not { } found)
            return null;
        return new JsonObject { ["range"] = Range(found.At.Name.Span), ["placeholder"] = found.At.Name.Symbol.Name };
    }

    private JsonObject Rename(JsonObject parameters)
    {
        var newName = parameters["newName"]?.GetValue<string>() ?? throw new RequestError(InvalidRequest, "no newName");
        if (NameAt(parameters) is not { } found)
            throw new RequestError(RequestFailed, "only an id, a let, node or port name, a module or a dynamic variable can be renamed");
        var symbol = found.At.Name.Symbol;
        if (RenameProblem(symbol, newName) is { } problem)
            throw new RequestError(RequestFailed, problem);
        var renamed = symbol with { Name = newName };
        var owner = Place(found.At).Uri;
        if (documents.Keys.Any(uri => (owner is null || uri == owner) && IndexOf(uri).Declares(renamed)))
            throw new RequestError(RequestFailed, $"{newName} is already declared where {symbol.Name} is");

        var changes = new JsonObject();
        foreach (var group in found.All.GroupBy(occurrence => occurrence.Uri))
        {
            changes[group.Key] = new JsonArray(group.Select(occurrence => (JsonNode)new JsonObject
            {
                ["range"] = Range(occurrence.Name.Span),
                ["newText"] = symbol.Kind == NameKind.Variable && !occurrence.Name.Quoted && !newName.All(Lexer.IsPathCharacter) ? $"\"{newName}\"" : newName,
            }).ToArray());
        }

        return new JsonObject { ["changes"] = changes };
    }

    private static string? RenameProblem(NameSymbol symbol, string newName)
    {
        if (symbol.Kind == NameKind.Variable)
            return Checker.VariablePathProblem(newName);
        if (newName.Length == 0 || !Lexer.IsIdentifierStart(newName[0]) || !newName.All(Lexer.IsIdentifierPart))
            return $"{newName} is not a name: a letter or _, then letters, digits and _";
        return Lexer.Keywords.Contains(newName) ? $"{newName} is a keyword" : null;
    }

    private static JsonObject Location(Occurrence occurrence) => new() { ["uri"] = occurrence.Uri, ["range"] = Range(occurrence.Name.Span) };

    private JsonObject? SignatureAt(JsonObject parameters)
    {
        var (text, line, column) = Place(parameters);
        if (SignatureHelp.At(text, line, column) is not { } place)
            return null;
        var modules = documents.Keys.SelectMany(uri => IndexOf(uri).Modules);
        if (SignatureHelp.For(place, catalog, modules) is not { } signature)
            return null;
        var parametersJson = new JsonArray(signature.ParameterOffsets()
            .Select(offsets => (JsonNode)new JsonObject { ["label"] = new JsonArray(offsets.Start, offsets.End) }).ToArray());
        return new JsonObject
        {
            ["signatures"] = new JsonArray(new JsonObject { ["label"] = signature.Label, ["parameters"] = parametersJson }),
            ["activeSignature"] = 0,
            ["activeParameter"] = signature.Active,
        };
    }

    private JsonArray CodeActions(JsonObject parameters)
    {
        var uri = Uri(parameters, "textDocument");
        var index = IndexOf(uri);
        var actions = new JsonArray();
        var diagnostics = parameters["context"]?["diagnostics"] as JsonArray ?? [];
        foreach (var diagnostic in diagnostics.OfType<JsonObject>())
        {
            if (diagnostic["source"]?.GetValue<string>() != Source)
                continue;
            var start = diagnostic["range"]!["start"]!;
            var position = new SourcePosition(start["line"]!.GetValue<int>() + 1, start["character"]!.GetValue<int>() + 1);
            var code = diagnostic["code"]?.GetValue<string>() ?? "";
            foreach (var fix in QuickFixes.ForFinding(code, diagnostic["message"]?.GetValue<string>() ?? "", position, index))
                actions.Add(Action(uri, fix, diagnostic, actions.Count == 0));
        }

        return actions;
    }

    private static JsonObject Action(string uri, QuickFix fix, JsonObject diagnostic, bool preferred)
    {
        var action = new JsonObject
        {
            ["title"] = fix.Title,
            ["kind"] = "quickfix",
            ["isPreferred"] = preferred,
            ["edit"] = new JsonObject
            {
                ["changes"] = new JsonObject
                {
                    [uri] = new JsonArray(new JsonObject { ["range"] = Range(fix.Start, fix.End), ["newText"] = fix.Text }),
                },
            },
        };
        action["diagnostics"] = new JsonArray(diagnostic.DeepClone());
        return action;
    }

    private JsonObject SemanticTokens(JsonObject parameters)
    {
        var index = IndexOf(Uri(parameters, "textDocument"));
        var data = new JsonArray();
        var previousLine = 1;
        var previousColumn = 1;
        var covered = new SourceSpan(0, 0, 0);
        foreach (var token in index.Semantics.OrderBy(token => token.Span.Line).ThenBy(token => token.Span.Column))
        {
            if (token.Span.Line == covered.Line && token.Span.Column < covered.EndColumn)
                continue;
            data.Add(token.Span.Line - previousLine);
            data.Add(token.Span.Line == previousLine ? token.Span.Column - previousColumn : token.Span.Column - 1);
            data.Add(token.Span.Length);
            data.Add((int)token.Kind);
            data.Add(token.Declaration ? 1 : 0);
            previousLine = token.Span.Line;
            previousColumn = token.Span.Column;
            covered = token.Span;
        }

        return new JsonObject { ["data"] = data };
    }

    // Each colour is lifted to read on the editor's background; the engine's own colour goes alongside it.
    private JsonObject TypeColorSpans(JsonObject parameters)
    {
        var index = IndexOf(Uri(parameters, "textDocument"));
        var background = TypeColors.ParseHex(parameters["background"]?.GetValue<string>()) ?? TypeColors.ParseHex(DefaultBackground)!.Value;
        var colors = new JsonArray();
        foreach (var type in index.Types)
        {
            var engine = TypeColors.Of(type.Name, ClrName(type.Name, type.ArgumentCount));
            if (type.Nullable && catalog is not null && ValueShapes.IsValueTypeName(type.Name, catalog))
                engine = TypeColors.Nullable(engine);
            colors.Add(ColorSpan(type.Span, type.Name, engine, background));
        }

        foreach (var literal in index.Literals)
            colors.Add(ColorSpan(literal.Span, literal.Type, TypeColors.Of(literal.Type), background));
        return new JsonObject { ["colors"] = colors };
    }

    private static JsonObject ColorSpan(SourceSpan span, string type, Rgba engine, Rgba background) => new()
    {
        ["range"] = Range(span),
        ["type"] = type,
        ["color"] = TypeColors.Legible(engine, background).Hex,
        ["engineColor"] = engine.Hex,
        ["alpha"] = engine.A,
    };

    // The engine's Type.Name carries the generic arity mark (`ValueField`1`) that the catalog's name leaves out.
    private string ClrName(string name, int argumentCount)
    {
        var encoded = catalog?.FindType(name)?.Encoded ?? catalog?.FindComponent(name, argumentCount)?.Encoded;
        var bare = name;
        if (encoded is not null)
        {
            var withoutAssembly = encoded[(encoded.IndexOf(']') + 1)..];
            var generic = withoutAssembly.IndexOfAny(['<', '`']);
            if (generic >= 0)
                withoutAssembly = withoutAssembly[..generic];
            bare = withoutAssembly[(withoutAssembly.LastIndexOfAny(['.', '+']) + 1)..];
        }

        return argumentCount > 0 ? $"{bare}`{argumentCount}" : bare;
    }

    private static JsonObject Range(SourceSpan span) =>
        Range(new SourcePosition(span.Line, span.Column), new SourcePosition(span.Line, span.EndColumn));

    private static JsonObject Range(SourcePosition start, SourcePosition end) => new()
    {
        ["start"] = Position(start.Line - 1, start.Column - 1),
        ["end"] = Position(end.Line - 1, end.Column - 1),
    };
}
