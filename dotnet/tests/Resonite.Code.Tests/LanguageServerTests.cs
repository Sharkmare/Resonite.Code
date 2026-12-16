using System.Diagnostics;
using System.Text.Json.Nodes;
using Resonite.Code.LanguageServer;

namespace Resonite.Code.Tests;

// Runs `resonite-code lsp` as its own process over standard input and output, as an editor does.
internal sealed class LanguageServerProcess : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private readonly Process process;
    private readonly MessageStream stream;
    private readonly List<JsonObject> notifications = [];
    private int nextId;

    public LanguageServerProcess(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "resonite-code.dll"));
        start.ArgumentList.Add("lsp");
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["RESONITE_CODE_CATALOG"] = "";
        process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        stream = new MessageStream(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
    }

    public JsonNode? Request(string method, JsonObject? parameters = null)
    {
        var id = ++nextId;
        stream.Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        while (true)
        {
            var message = ReadWithin() ?? throw new InvalidOperationException($"the server closed its output before answering {method}");
            if (message["id"]?.GetValue<int>() == id && message["method"] is null)
            {
                if (message["error"] is { } error)
                    throw new InvalidOperationException($"{method}: {error["message"]}");
                return message["result"];
            }

            notifications.Add(message);
        }
    }

    public void Notify(string method, JsonObject parameters) =>
        stream.Write(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

    // The diagnostics the server publishes next for a document.
    public JsonArray DiagnosticsFor(string uri)
    {
        while (true)
        {
            var found = notifications.FindIndex(message => message["method"]?.GetValue<string>() == "textDocument/publishDiagnostics"
                && message["params"]!["uri"]!.GetValue<string>() == uri);
            if (found >= 0)
            {
                var message = notifications[found];
                notifications.RemoveAt(found);
                return message["params"]!["diagnostics"]!.AsArray();
            }

            notifications.Add(ReadWithin() ?? throw new InvalidOperationException($"the server closed its output before diagnostics for {uri}"));
        }
    }

    public void Open(string uri, string text) => Notify("textDocument/didOpen", new JsonObject
    {
        ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "rcode", ["version"] = 1, ["text"] = text },
    });

    public void Close(string uri)
    {
        Notify("textDocument/didClose", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri } });
        DiagnosticsFor(uri);
        notifications.Clear();
    }

    public int Exit()
    {
        Request("shutdown");
        Notify("exit", []);
        Assert.True(process.WaitForExit(Patience), "the server did not exit");
        return process.ExitCode;
    }

    public int ExitWithoutShutdown()
    {
        Notify("exit", []);
        Assert.True(process.WaitForExit(Patience), "the server did not exit");
        return process.ExitCode;
    }

    public void Dispose()
    {
        if (!process.HasExited)
            process.Kill();
        process.Dispose();
    }

    private JsonObject? ReadWithin()
    {
        var read = Task.Run(stream.Read);
        Assert.True(read.Wait(Patience), "the server did not answer in time");
        return read.Result;
    }
}

public sealed class LanguageServerTests
{
    private static JsonObject Initialize(LanguageServerProcess server) =>
        server.Request("initialize", new JsonObject
        {
            ["processId"] = null,
            ["rootUri"] = null,
            ["capabilities"] = new JsonObject(),
            ["initializationOptions"] = new JsonObject { ["catalog"] = RepositoryPaths.TestCatalogPath, ["uiVocabulary"] = UiVocabularyFile.Path },
        })!.AsObject();

    private static JsonObject Document(string uri) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = uri },
        ["options"] = new JsonObject { ["tabSize"] = 2, ["insertSpaces"] = true },
    };

    private static JsonObject At(string uri, int line, int character) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = uri },
        ["position"] = new JsonObject { ["line"] = line, ["character"] = character },
    };

    [Fact]
    public void EveryFixtureIsPublishedWithItsExpectedFindings()
    {
        using var server = new LanguageServerProcess();
        var capabilities = Initialize(server)["capabilities"]!;
        Assert.True(capabilities["hoverProvider"]!.GetValue<bool>());
        Assert.NotNull(capabilities["completionProvider"]);
        server.Notify("initialized", []);

        var fixtures = Directory.EnumerateFiles(RepositoryPaths.CheckFixtures, "*.rcode").Order(StringComparer.Ordinal).ToList();
        foreach (var path in fixtures)
        {
            var uri = new Uri(path).AbsoluteUri;
            server.Open(uri, File.ReadAllText(path));
            var published = server.DiagnosticsFor(uri)
                .Select(diagnostic => $"{diagnostic!["code"]}@{diagnostic["range"]!["start"]!["line"]!.GetValue<int>() + 1}")
                .Order(StringComparer.Ordinal).ToList();
            var expected = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(path, null) + ".expected.json"))!["findings"]!.AsArray()
                .Select(finding => $"{finding!["code"]}@{finding["line"]}")
                .Order(StringComparer.Ordinal).ToList();
            Assert.True(expected.SequenceEqual(published), $"{Path.GetFileName(path)}: expected [{string.Join(", ", expected)}], published [{string.Join(", ", published)}]");
            server.Close(uri);
        }

        Assert.Equal(0, server.Exit());
    }

    [Theory]
    [InlineData("object X {\n  BoxCollider {\n    \n  }\n}\n", 2, 4, "Size", "Enabled")]
    [InlineData("object X {\n  BoxCollider {\n    Type = \n  }\n}\n", 2, 11, "StaticTrigger", "HapticSampler")]
    [InlineData("object X {\n  \n}\n", 1, 2, "BoxMesh", "slot")]
    [InlineData("object X {\n  var Door/Open: \n}\n", 1, 17, "float3", "bool")]
    [InlineData("graph G {\n  let x = Round_Float(\n}\n", 1, 22, "N", null)]
    [InlineData("graph G {\n  when ButtonEvents(Button = @b).\n}\n", 1, 33, "Pressed", "GlobalPoint")]
    [InlineData("graph G {\n  \n}\n", 1, 2, "If", "when")]
    [InlineData("object X {\n  ValueField<bool> {\n    \n  }\n}\n", 2, 4, "Value", null)]
    public void CompletionOffersWhatTheCatalogHasForThePlace(string text, int line, int character, string first, string? second)
    {
        using var server = new LanguageServerProcess();
        Initialize(server);
        const string uri = "file:///completion.rcode";
        server.Open(uri, text);
        var labels = server.Request("textDocument/completion", At(uri, line, character))!["items"]!.AsArray()
            .Select(item => item!["label"]!.GetValue<string>()).ToList();
        Assert.Contains(first, labels);
        if (second is not null)
            Assert.Contains(second, labels);
        Assert.Equal(0, server.Exit());
    }

    [Theory]
    [InlineData("ui U {\n  \n}\n", 1, 2, "styles|canvas|slider", "toggle")]
    [InlineData("ui U {\n  canvas {\n    \n  }\n}\n", 2, 4, "size|vstack|repeat", "bind|press|count")]
    [InlineData("ui U {\n  canvas {\n    text {\n      \n    }\n  }\n}\n", 3, 6, "content", "vstack|bind|press")]
    [InlineData("ui U {\n  canvas {\n    slider {\n      \n    }\n  }\n}\n", 3, 6, "value|bind", "press")]
    [InlineData("ui U {\n  canvas {\n    button {\n      \n    }\n  }\n}\n", 3, 6, "press", "bind")]
    [InlineData("ui U {\n  canvas {\n    repeat {\n      \n    }\n  }\n}\n", 3, 6, "count|var|panel", "bind")]
    [InlineData("ui U {\n  styles {\n    label {\n      \n    }\n  }\n  canvas\n}\n", 3, 6, "use|textColor|preferredHeight", "size")]
    [InlineData("ui U {\n  canvas {\n    text style {\n      \n    }\n  }\n}\n", 3, 6, "textColor", "content")]
    [InlineData("ui U {\n  canvas {\n    slider {\n      valueType = \n    }\n  }\n}\n", 3, 18, "\"float\"|\"long\"", "\"string\"")]
    [InlineData("ui U {\n  canvas {\n    slider as gain\n    slider {\n      bind \n    }\n  }\n}\n", 4, 11, "@gain", "@later")]
    [InlineData("ui U {\n  canvas {\n    slider as gain\n    slider {\n      bind @\n    }\n  }\n}\n", 4, 12, "gain", "@gain")]
    [InlineData("ui U {\n  canvas {\n    button {\n      press \n    }\n  }\n}\n", 3, 12, "toggle|cycle|impulse", "bind")]
    [InlineData("ui U {\n  canvas {\n    panel as flag\n    button {\n      press toggle \n    }\n    slider as later\n  }\n}\n", 4, 19, "@flag|@later", "toggle")]
    [InlineData("ui U {\n  styles {\n    label { textColor = \"text\" }\n  }\n  canvas {\n    text style \n  }\n}\n", 5, 15, "label", "textColor")]
    public void CompletionInsideAUiBlockComesFromTheVocabulary(string text, int line, int character, string expectedLabels, string? absentLabels)
    {
        using var server = new LanguageServerProcess();
        Initialize(server);
        const string uri = "file:///ui-completion.rcode";
        server.Open(uri, text);
        var labels = server.Request("textDocument/completion", At(uri, line, character))!["items"]!.AsArray()
            .Select(item => item!["label"]!.GetValue<string>()).ToList();
        foreach (var expected in expectedLabels.Split('|'))
            Assert.Contains(expected, labels);
        foreach (var absent in absentLabels?.Split('|') ?? [])
            Assert.DoesNotContain(absent, labels);
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void EveryListedPropAndStyleKeyIsOffered()
    {
        var vocabulary = UiVocabularyFile.Instance;
        using var server = new LanguageServerProcess();
        Initialize(server);
        const string uri = "file:///ui-all.rcode";
        List<string> LabelsFor(string text, int line, int character)
        {
            server.Open(uri, text);
            return server.Request("textDocument/completion", At(uri, line, character))!["items"]!.AsArray().Select(item => item!["label"]!.GetValue<string>()).ToList();
        }

        Assert.Empty(vocabulary.StyleKeys.Except(LabelsFor("ui U {\n  styles {\n    s {\n      \n    }\n  }\n  canvas\n}\n", 3, 6)));
        foreach (var (type, names) in vocabulary.Types.Where(entry => entry.Key != "canvas"))
        {
            var offered = LabelsFor($"ui U {{\n  canvas {{\n    {type} {{\n      \n    }}\n  }}\n}}\n", 3, 6);
            Assert.Empty(names.Props.Except(offered));
            Assert.Equal(names.Bind, offered.Contains("bind"));
            Assert.Equal(names.Action, offered.Contains("press"));
        }

        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void ATopLevelPlaceOffersUi()
    {
        using var server = new LanguageServerProcess();
        Initialize(server);
        server.Open("file:///top.rcode", "\n");
        var labels = server.Request("textDocument/completion", At("file:///top.rcode", 0, 0))!["items"]!.AsArray()
            .Select(item => item!["label"]!.GetValue<string>()).ToList();
        Assert.Contains("ui", labels);
        Assert.Equal(0, server.Exit());
    }

    [Theory]
    [InlineData("object X {\n  BoxCollider { Size = float3(1, 1, 1) }\n}\n", 1, 4, "[FrooxEngine]FrooxEngine.BoxCollider")]
    [InlineData("object X {\n  BoxCollider {\n    Size = float3(1, 1, 1)\n  }\n}\n", 2, 5, "field `float3`")]
    [InlineData("graph G {\n  when ButtonEvents(Button = @b).Pressed {\n  }\n}\n", 1, 10, "impulse output Pressed")]
    [InlineData("graph G {\n  when ButtonEvents(Button = @b).Pressed {\n  }\n}\n", 1, 36, "impulse output")]
    public void HoverDescribesTheWordFromTheCatalog(string text, int line, int character, string expected)
    {
        using var server = new LanguageServerProcess();
        Initialize(server);
        const string uri = "file:///hover.rcode";
        server.Open(uri, text);
        var hover = server.Request("textDocument/hover", At(uri, line, character));
        Assert.NotNull(hover);
        Assert.Contains(expected, hover!["contents"]!["value"]!.GetValue<string>());
        Assert.Equal(0, server.Exit());
    }

    // A computed-member finding only a catalog gives proves the server generated one from the install.
    [InstallFact]
    public void WithAnInstallAndNoCatalogTheServerGeneratesOne()
    {
        InstallFactAttribute.RequiredDirectory();

        using var server = new LanguageServerProcess();
        server.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        const string uri = "file:///generated.rcode";
        server.Open(uri, "object X {\n  AppVersion { VersionNumber = \"1\" }\n}\n");
        Assert.Equal("computed-member", Assert.Single(server.DiagnosticsFor(uri))!["code"]!.GetValue<string>());
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void WithoutACatalogOnlySyntaxIsChecked()
    {
        using var server = new LanguageServerProcess("--resonite", Path.Combine(RepositoryPaths.Root, "no-install-here"));
        server.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        const string uri = "file:///plain.rcode";
        server.Open(uri, "object X {\n  NoSuchComponent\n}\n");
        Assert.Empty(server.DiagnosticsFor(uri));
        server.Open("file:///broken.rcode", "object X {\n");
        Assert.Single(server.DiagnosticsFor("file:///broken.rcode"));
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void AnUnknownRequestIsRefusedAndExitWithoutShutdownIsOne()
    {
        using var server = new LanguageServerProcess();
        Initialize(server);
        Assert.Throws<InvalidOperationException>(() => server.Request("resoniteCode/noSuchRequest", Document("file:///x.rcode")));
        Assert.Equal(1, server.ExitWithoutShutdown());
    }
}
