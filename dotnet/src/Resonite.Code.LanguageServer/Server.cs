using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;
using Resonite.Code.Ui;

namespace Resonite.Code.LanguageServer;

public sealed partial class Server
{
    private const int MethodNotFound = -32601;
    private const int InvalidRequest = -32600;
    private const int ServerNotInitialized = -32002;
    private const int FullSync = 1;
    private const int ErrorSeverity = 1;
    private const string Source = "resonite-code";
    private const int WarningSeverity = 2;

    private readonly MessageStream stream;
    private readonly Func<JsonObject?, Catalog?> loadCatalog;
    private readonly Dictionary<string, string> documents = new(StringComparer.Ordinal);
    private Catalog? catalog;
    private UiVocabulary? uiVocabulary;
    private bool initialized;
    private bool shutdownRequested;

    // loadCatalog gets the client's initializationOptions and returns null to check syntax only.
    public Server(MessageStream stream, Func<JsonObject?, Catalog?> loadCatalog)
    {
        this.stream = stream;
        this.loadCatalog = loadCatalog;
    }

    public TextWriter Log { get; init; } = TextWriter.Null;

    // The exit code LSP asks for: 0 after a shutdown request, 1 otherwise.
    public int Run()
    {
        while (stream.Read() is { } message)
        {
            var method = message["method"]?.GetValue<string>();
            var id = message["id"];
            if (method == "exit")
                return shutdownRequested ? 0 : 1;
            try
            {
                var result = Handle(method, message["params"] as JsonObject, id is not null);
                if (id is not null)
                    stream.Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
            }
            catch (RequestError error)
            {
                if (id is not null)
                    stream.Write(new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id.DeepClone(),
                        ["error"] = new JsonObject { ["code"] = error.Code, ["message"] = error.Message },
                    });
            }
        }

        return shutdownRequested ? 0 : 1;
    }

    private JsonNode? Handle(string? method, JsonObject? parameters, bool isRequest)
    {
        if (method is null)
            throw new RequestError(InvalidRequest, "a message without a method");
        if (!initialized && method != "initialize")
        {
            if (isRequest)
                throw new RequestError(ServerNotInitialized, "the server is not initialized");
            return null;
        }

        switch (method)
        {
            case "initialize":
                initialized = true;
                catalog = loadCatalog(parameters?["initializationOptions"] as JsonObject);
                uiVocabulary = LoadUiVocabulary(parameters?["initializationOptions"] as JsonObject);
                Log.WriteLine(catalog is null ? "no catalog: syntax only" : $"catalog of engine {catalog.EngineVersion}");
                return Capabilities();
            case "initialized":
                return null;
            case "shutdown":
                shutdownRequested = true;
                return null;
            case "textDocument/didOpen":
                indexes.Remove(Uri(parameters, "textDocument"));
                documents[Uri(parameters, "textDocument")] = parameters!["textDocument"]!["text"]!.GetValue<string>();
                PublishAll();
                return null;
            case "textDocument/didChange":
                var changes = parameters!["contentChanges"]!.AsArray();
                indexes.Remove(Uri(parameters, "textDocument"));
                if (changes.Count > 0)
                    documents[Uri(parameters, "textDocument")] = changes[^1]!["text"]!.GetValue<string>();
                PublishAll();
                return null;
            case "textDocument/didClose":
                var closed = Uri(parameters, "textDocument");
                documents.Remove(closed);
                indexes.Remove(closed);
                Publish(closed, []);
                PublishAll();
                return null;
            case "textDocument/completion":
                return Completions(parameters!);
            case "textDocument/hover":
                return HoverAt(parameters!);
            case var navigation when IsNavigation(navigation):
                return Navigation(navigation, parameters!);
            default:
                if (isRequest)
                    throw new RequestError(MethodNotFound, $"{method} is not supported");
                return null;
        }
    }

    private static JsonObject Capabilities()
    {
        var capabilities = new JsonObject
        {
            ["textDocumentSync"] = FullSync,
            ["completionProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray(".", "(", ",", "<", ":") },
            ["hoverProvider"] = true,
        };
        AddNavigationCapabilities(capabilities);
        return new JsonObject { ["capabilities"] = capabilities, ["serverInfo"] = new JsonObject { ["name"] = Source } };
    }

    private void PublishAll()
    {
        var library = new List<ModuleDeclaration>();
        foreach (var text in documents.Values)
        {
            try
            {
                library.AddRange(Parser.Parse(text).Modules);
            }
            catch (SyntaxException)
            {
            }
        }

        foreach (var (uri, text) in documents)
            Publish(uri, Diagnose(text, library));
    }

    private static UiVocabulary? LoadUiVocabulary(JsonObject? options)
    {
        string? path = options?["uiVocabulary"]?.GetValue<string>();
        return string.IsNullOrEmpty(path) ? null : UiVocabulary.Load(path);
    }

    private IReadOnlyList<Finding> Diagnose(string text, List<ModuleDeclaration> library)
    {
        if (catalog is not null)
            return Checker.Check(text, catalog, library, uiVocabulary).Findings;
        try
        {
            Parser.Parse(text);
            return [];
        }
        catch (SyntaxException exception)
        {
            return [new Finding(FindingCodes.Syntax, Severity.Error, exception.Position, exception.Message)];
        }
    }

    private void Publish(string uri, IReadOnlyList<Finding> findings)
    {
        var text = documents.GetValueOrDefault(uri, "");
        var diagnostics = new JsonArray();
        foreach (var finding in findings)
        {
            diagnostics.Add(new JsonObject
            {
                ["range"] = FindingRange(text, finding.Position),
                ["severity"] = finding.Severity == Severity.Error ? ErrorSeverity : WarningSeverity,
                ["code"] = finding.Code,
                ["source"] = Source,
                ["message"] = finding.Message,
            });
        }

        stream.Write(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "textDocument/publishDiagnostics",
            ["params"] = new JsonObject { ["uri"] = uri, ["diagnostics"] = diagnostics },
        });
    }

    private JsonObject Completions(JsonObject parameters)
    {
        var (text, line, column) = Place(parameters);
        var items = new JsonArray();
        var uiCompletions = uiVocabulary is null ? null : UiCompletions.At(text, line, column, uiVocabulary);
        if (uiCompletions is not null)
        {
            foreach (var completion in uiCompletions)
                items.Add(new JsonObject { ["label"] = completion.Label, ["kind"] = (int)completion.Kind, ["detail"] = completion.Detail });
        }
        else if (catalog is not null && CursorContexts.At(text, line, column) is { } context)
        {
            foreach (var completion in new CatalogAnswers(catalog).Complete(context).DistinctBy(completion => completion.Label))
            {
                var item = new JsonObject { ["label"] = completion.Label, ["kind"] = (int)completion.Kind };
                if (completion.Detail is not null)
                    item["detail"] = completion.Detail;
                items.Add(item);
            }
        }

        return new JsonObject { ["isIncomplete"] = false, ["items"] = items };
    }

    private JsonObject? HoverAt(JsonObject parameters)
    {
        var (text, line, column) = Place(parameters);
        if (catalog is null)
            return null;
        var offset = CursorContexts.Offset(text, line, column);
        var start = offset;
        while (start > 0 && Lexer.IsIdentifierPart(text[start - 1]))
            start--;
        var end = offset;
        while (end < text.Length && Lexer.IsIdentifierPart(text[end]))
            end++;
        if (start == end)
            return null;
        var word = text[start..end];
        var startColumn = column - (offset - start);
        var markdown = new CatalogAnswers(catalog).Hover(CursorContexts.At(text, line, startColumn), word);
        if (markdown is null)
            return null;
        return new JsonObject
        {
            ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = markdown },
            ["range"] = new JsonObject
            {
                ["start"] = Position(line - 1, startColumn - 1),
                ["end"] = Position(line - 1, startColumn - 1 + end - start),
            },
        };
    }

    // An LSP position counts from 0 in UTF-16 units, as the lexer's columns do from 1.
    private (string Text, int Line, int Column) Place(JsonObject parameters)
    {
        var text = documents.GetValueOrDefault(Uri(parameters, "textDocument"), "");
        var position = parameters["position"]!;
        return (text, position["line"]!.GetValue<int>() + 1, position["character"]!.GetValue<int>() + 1);
    }

    // A finding marks the word or symbol that starts at its position.
    private static JsonObject FindingRange(string text, SourcePosition position)
    {
        var offset = CursorContexts.Offset(text, position.Line, position.Column);
        var end = offset;
        while (end < text.Length && Lexer.IsIdentifierPart(text[end]))
            end++;
        var length = Math.Max(1, end - offset);
        return new JsonObject
        {
            ["start"] = Position(position.Line - 1, position.Column - 1),
            ["end"] = Position(position.Line - 1, position.Column - 1 + length),
        };
    }

    private static JsonObject Position(int line, int character) => new() { ["line"] = line, ["character"] = character };

    private static string Uri(JsonObject? parameters, string key) =>
        parameters?[key]?["uri"]?.GetValue<string>() ?? throw new RequestError(InvalidRequest, $"no {key}.uri");

    private sealed class RequestError(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }
}
