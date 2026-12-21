using System.Text.Json.Nodes;

namespace Resonite.Code.Tests;

/// <summary>Each feature driven over standard input and output, as an editor drives it.</summary>
public sealed class LanguageServerFeatureTests
{
    private static readonly string Door = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "examples", "sliding_door.rcode")).Replace("\r\n", "\n");

    // Breaks the parser three ways, with items on both sides of each break.
    private const string Broken = """
        object Broken {
          slot First {
            BoxMesh as mesh
          }
          slot "Unclosed string {
          = = =
          slot After as after {
            TouchButton as press
          }
        }
        graph Later {
          let count = StoredValue<int>()
          when ButtonEvents(Button = @press).Pressed {
        """;

    private const string SnappedModule = """
        module Snapped {
          in value: float
          in step: float = 1
          out snapped: float = Round_Float(N = value / step) * step
        }
        """;

    private const string SnappedUse = """
        graph Uses {
          let rounded = Snapped(value = 2.5, step = 0.5).snapped
          let again = Snapped(value = rounded)
        }
        """;

    private static LanguageServerProcess Start()
    {
        var server = new LanguageServerProcess();
        server.Request("initialize", new JsonObject
        {
            ["processId"] = null,
            ["rootUri"] = null,
            ["capabilities"] = new JsonObject(),
            ["initializationOptions"] = new JsonObject { ["catalog"] = RepositoryPaths.TestCatalogPath },
        });
        server.Notify("initialized", []);
        return server;
    }

    private static JsonObject Document(string uri) => new() { ["textDocument"] = new JsonObject { ["uri"] = uri } };

    private static JsonObject At(string uri, int line, int character) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = uri },
        ["position"] = new JsonObject { ["line"] = line, ["character"] = character },
    };

    // The 0-based place of the n-th (from 0) occurrence of `word` in text, `offset` characters into it.
    private static (int Line, int Character) Find(string text, string word, int occurrence = 0, int offset = 0)
    {
        var at = -1;
        for (var count = 0; count <= occurrence; count++)
        {
            at = text.IndexOf(word, at + 1, StringComparison.Ordinal);
            Assert.True(at >= 0, $"'{word}' occurs fewer than {occurrence + 1} times");
        }

        at += offset;
        var line = text[..at].Count(character => character == '\n');
        return (line, at == 0 ? 0 : at - (text.LastIndexOf('\n', at - 1) + 1));
    }

    private static JsonObject AtWord(string uri, string text, string word, int occurrence = 0, int offset = 1)
    {
        var (line, character) = Find(text, word, occurrence, offset);
        return At(uri, line, character);
    }

    private static string Apply(string text, JsonArray edits)
    {
        var lines = text.Split('\n');
        int Offset(JsonNode position)
        {
            var line = position["line"]!.GetValue<int>();
            return lines.Take(line).Sum(part => part.Length + 1) + position["character"]!.GetValue<int>();
        }

        foreach (var edit in edits.OrderByDescending(edit => Offset(edit!["range"]!["start"]!)))
        {
            var start = Offset(edit!["range"]!["start"]!);
            var end = Offset(edit["range"]!["end"]!);
            text = text[..start] + edit["newText"]!.GetValue<string>() + text[end..];
        }

        return text;
    }

    private static string Word(string text, JsonNode range)
    {
        var lines = text.Split('\n');
        var line = lines[range["start"]!["line"]!.GetValue<int>()];
        return line[range["start"]!["character"]!.GetValue<int>()..range["end"]!["character"]!.GetValue<int>()];
    }

    // Ordinal, since an ICU culture comparison in xUnit's string Contains does not match "\n".
    private static void HasText(string text, string expected) =>
        Assert.True(text.Contains(expected, StringComparison.Ordinal), $"'{expected}' is not in:\n{text}");

    private static IEnumerable<string> Flatten(JsonArray symbols, string prefix = "")
    {
        foreach (var symbol in symbols)
        {
            var path = prefix + symbol!["name"]!.GetValue<string>();
            yield return path;
            foreach (var child in Flatten(symbol["children"]!.AsArray(), path + " > "))
                yield return child;
        }
    }

    [Fact]
    public void TheOutlineListsObjectsSlotsComponentsAndGraphChains()
    {
        using var server = Start();
        const string uri = "file:///door.rcode";
        server.Open(uri, Door);
        var paths = Flatten(server.Request("textDocument/documentSymbol", Document(uri))!.AsArray()).ToList();
        Assert.Contains("Sliding Door > Panel > BoxMesh", paths);
        Assert.Contains("Sliding Door > Toggle Button > TouchButton", paths);
        Assert.Contains("Sliding Door > Logic > Door Logic > runs HostUser()", paths);
        Assert.Contains("Sliding Door > Logic > Door Logic > when ButtonEvents(Button = @press).Pressed > $Door/IsOpen := !$Door/IsOpen", paths);
        Assert.Contains(paths, path => path.StartsWith("Sliding Door > Logic > Door Logic > drive @panel.Position = ValueSmoothLerp<float3>(", StringComparison.Ordinal));
        Assert.Contains("Sliding Door > IsOpen", paths.Select(path => path.Replace("Door/IsOpen", "IsOpen")));

        var top = server.Request("textDocument/documentSymbol", Document(uri))!.AsArray().Single()!;
        Assert.Equal(1, top["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Equal(Door.TrimEnd('\n').Split('\n').Length - 1, top["range"]!["end"]!["line"]!.GetValue<int>());
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void TheOutlineHoldsWhileTheTextDoesNotParse()
    {
        using var server = Start();
        const string uri = "file:///broken.rcode";
        server.Open(uri, Broken);
        Assert.Contains(server.DiagnosticsFor(uri), diagnostic => diagnostic!["code"]!.GetValue<string>() == "syntax");
        var paths = Flatten(server.Request("textDocument/documentSymbol", Document(uri))!.AsArray()).ToList();
        Assert.Contains("Broken > First > BoxMesh", paths);
        Assert.Contains("Broken > After > TouchButton", paths);
        Assert.Contains("Later > count", paths);
        Assert.Contains("Later > when ButtonEvents(Button = @press).Pressed", paths);
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void BlocksMultiLineCallsAndCommentRunsFold()
    {
        using var server = Start();
        const string uri = "file:///fold.rcode";
        var text = "// one\n// two\nobject X {\n  slot A {\n    BoxMesh\n  }\n}\ngraph G {\n  drive @x.Position = ValueSmoothLerp<float3>(\n    Input = float3(0, 0, 0),\n    Speed = 6)\n}\n";
        server.Open(uri, text);
        var folds = server.Request("textDocument/foldingRange", Document(uri))!.AsArray()
            .Select(fold => $"{fold!["startLine"]}-{fold["endLine"]}{(fold["kind"] is { } kind ? ":" + kind : "")}").ToList();
        Assert.Equal(["0-1:comment", "2-5", "3-4", "7-10", "8-9"], folds);
        Assert.Equal(0, server.Exit());
    }

    [Theory]
    [InlineData("graph G {\n  let s = ValueSmoothLerp<float3>(", 0, "Input")]
    [InlineData("graph G {\n  let s = ValueSmoothLerp<float3>(Input = float3(0, 0, 0), ", 1, "Speed")]
    [InlineData("graph G {\n  let s = ValueSmoothLerp<float3>(Speed = 2, ", 0, "Input")]
    [InlineData("graph G {\n  let s = ValueSmoothLerp<float3>(Sp", 1, "Speed")]
    [InlineData("graph G {\n  let s = ValueSmoothLerp<float3>(Speed = 2, Input = ", 0, "Input")]
    public void SignatureHelpNamesTheActivePort(string text, int active, string activeName)
    {
        using var server = Start();
        const string uri = "file:///signature.rcode";
        server.Open(uri, text);
        var lines = text.Split('\n');
        var help = server.Request("textDocument/signatureHelp", At(uri, lines.Length - 1, lines[^1].Length));
        Assert.NotNull(help);
        var signature = help!["signatures"]![0]!;
        var label = signature["label"]!.GetValue<string>();
        Assert.Equal("ValueSmoothLerp<float3>(Input: float3, Speed: float)", label);
        Assert.Equal(active, help["activeParameter"]!.GetValue<int>());
        var offsets = signature["parameters"]![active]!["label"]!.AsArray();
        Assert.StartsWith(activeName + ":", label[offsets[0]!.GetValue<int>()..offsets[1]!.GetValue<int>()]);
        Assert.Equal(0, server.Exit());
    }

    // Inside a value constructor the innermost call is float3, which has no ports to show.
    [Fact]
    public void SignatureHelpFollowsTheInnermostCall()
    {
        using var server = Start();
        const string uri = "file:///inner.rcode";
        const string text = "graph G {\n  let s = ValueSmoothLerp<float3>(Input = float3(1, ";
        server.Open(uri, text);
        Assert.Null(server.Request("textDocument/signatureHelp", At(uri, 1, text.Split('\n')[1].Length)));
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void SignatureHelpReadsAModuleFromAnotherOpenDocument()
    {
        using var server = Start();
        server.Open("file:///snapped.rcode", SnappedModule);
        const string uri = "file:///use.rcode";
        const string text = "graph G {\n  let r = Snapped(value = 1, ";
        server.Open(uri, text);
        var help = server.Request("textDocument/signatureHelp", At(uri, 1, text.Split('\n')[1].Length))!;
        Assert.Equal("Snapped(value: float, step: float)", help["signatures"]![0]!["label"]!.GetValue<string>());
        Assert.Equal(1, help["activeParameter"]!.GetValue<int>());
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void AnIdGoesToItsDeclarationAndListsItsReferences()
    {
        using var server = Start();
        const string uri = "file:///door.rcode";
        server.Open(uri, Door);
        var definition = server.Request("textDocument/definition", AtWord(uri, Door, "@press", 0, 2))!.AsArray().Single()!;
        var declaredAt = Find(Door, "as press", 0, 3);
        Assert.Equal(declaredAt.Line, definition["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Equal(declaredAt.Character, definition["range"]!["start"]!["character"]!.GetValue<int>());

        var references = server.Request("textDocument/references", AtWord(uri, Door, "panel_mesh", 0, 2))!.AsArray();
        Assert.Equal(2, references.Count);
        Assert.All(references, reference => Assert.Equal("panel_mesh", Word(Door, reference!["range"]!)));

        var variable = server.Request("textDocument/references", AtWord(uri, Door, "$Door/IsOpen", 0, 3))!.AsArray();
        Assert.Equal(4, variable.Count);
        Assert.Null(server.Request("textDocument/definition", AtWord(uri, Door, "ButtonEvents", 0, 2)));
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void AnIdInAListElementReferenceGoesToItsDeclarationAndRenamesWithIt()
    {
        const string text = """
            object Face {
              BoxMesh as shape
              SkinnedMeshRenderer as body { Mesh = @shape; BlendShapeWeights = [0, 1] }
              BooleanValueDriver<float> { TargetField = @body.BlendShapeWeights[1] }
            }
            """;
        using var server = Start();
        const string uri = "file:///face.rcode";
        server.Open(uri, text);
        var definition = server.Request("textDocument/definition", AtWord(uri, text, "@body", 0, 2))!.AsArray().Single()!;
        Assert.Equal(Find(text, "as body", 0, 3).Line, definition["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Equal(2, server.Request("textDocument/references", AtWord(uri, text, "@body", 0, 2))!.AsArray().Count);
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void RenameChangesEveryUseOfTheNameAndNoOtherScope()
    {
        const string text = """
            object First {
              TouchButton as press
              slot Logic {
                graph G {
                  runs HostUser()
                  when ButtonEvents(Button = @press).Pressed {
                    StartAsyncTask() as task
                  }
                }
              }
            }
            object Second {
              TouchButton as press
              BoxCollider { Size = float3(1, 1, 1) }
              ValueCopy<float3> { Source = @press }
            }
            """;
        using var server = Start();
        const string uri = "file:///rename.rcode";
        server.Open(uri, text);
        var edits = server.Request("textDocument/rename", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["position"] = AtWord(uri, text, "@press", 0, 2)["position"]!.DeepClone(),
            ["newName"] = "pressed",
        })!["changes"]![uri]!.AsArray();
        var renamed = Apply(text, edits);
        Assert.Equal(2, edits.Count);
        HasText(renamed, "TouchButton as pressed\n  slot Logic");
        Assert.Contains("Button = @pressed", renamed);
        HasText(renamed, "TouchButton as press\n  BoxCollider");
        Assert.Contains("Source = @press }", renamed);

        var prepared = server.Request("textDocument/prepareRename", AtWord(uri, text, "as task", 0, 4))!;
        Assert.Equal("task", prepared["placeholder"]!.GetValue<string>());
        Assert.Null(server.Request("textDocument/prepareRename", AtWord(uri, text, "HostUser", 0, 2)));

        Assert.Throws<InvalidOperationException>(() => server.Request("textDocument/rename", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["position"] = AtWord(uri, text, "as press", 0, 4)["position"]!.DeepClone(),
            ["newName"] = "when",
        }));
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void RenameRefusesANameAlreadyDeclaredInTheSameScope()
    {
        using var server = Start();
        const string uri = "file:///clash.rcode";
        server.Open(uri, Door);
        var refused = Assert.Throws<InvalidOperationException>(() => server.Request("textDocument/rename", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["position"] = AtWord(uri, Door, "as press", 0, 4)["position"]!.DeepClone(),
            ["newName"] = "panel",
        }));
        Assert.Contains("already declared", refused.Message);
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void AModuleAndItsPortsRenameAcrossOpenDocuments()
    {
        using var server = Start();
        const string moduleUri = "file:///snapped.rcode";
        const string useUri = "file:///uses.rcode";
        server.Open(moduleUri, SnappedModule);
        server.Open(useUri, SnappedUse);

        var moduleEdits = server.Request("textDocument/rename", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = useUri },
            ["position"] = AtWord(useUri, SnappedUse, "Snapped", 0, 2)["position"]!.DeepClone(),
            ["newName"] = "Quantized",
        })!["changes"]!;
        Assert.Contains("module Quantized {", Apply(SnappedModule, moduleEdits[moduleUri]!.AsArray()));
        var renamedUse = Apply(SnappedUse, moduleEdits[useUri]!.AsArray());
        Assert.Equal(2, renamedUse.Split("Quantized(").Length - 1);

        var portEdits = server.Request("textDocument/rename", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = moduleUri },
            ["position"] = AtWord(moduleUri, SnappedModule, "in value", 0, 4)["position"]!.DeepClone(),
            ["newName"] = "input",
        })!["changes"]!;
        var module = Apply(SnappedModule, portEdits[moduleUri]!.AsArray());
        Assert.Contains("in input: float", module);
        Assert.Contains("N = input / step", module);
        var uses = Apply(SnappedUse, portEdits[useUri]!.AsArray());
        Assert.Contains("Snapped(input = 2.5, step = 0.5)", uses);
        Assert.Contains("Snapped(input = rounded)", uses);

        var output = server.Request("textDocument/references", AtWord(useUri, SnappedUse, ".snapped", 0, 2))!.AsArray();
        Assert.Equal(2, output.Count);
        Assert.Equal(0, server.Exit());
    }

    private static string FixAndRecheck(LanguageServerProcess server, string uri, string text, string title)
    {
        var diagnostics = server.DiagnosticsFor(uri);
        Assert.NotEmpty(diagnostics);
        var actions = server.Request("textDocument/codeAction", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["range"] = diagnostics[0]!["range"]!.DeepClone(),
            ["context"] = new JsonObject { ["diagnostics"] = diagnostics.DeepClone() },
        })!.AsArray();
        var action = actions.FirstOrDefault(candidate => candidate!["title"]!.GetValue<string>() == title);
        Assert.True(action is not null, $"no action '{title}' among [{string.Join(", ", actions.Select(candidate => candidate!["title"]))}]");
        var fixedText = Apply(text, action!["edit"]!["changes"]![uri]!.AsArray());
        server.Notify("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = 2 },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = fixedText }),
        });
        Assert.Empty(server.DiagnosticsFor(uri));
        return fixedText;
    }

    [Theory]
    [InlineData("unknown_component.rcode", "Replace BoxColider with BoxCollider")]
    [InlineData("unknown_node.rcode", "Replace HostUsr with HostUser")]
    [InlineData("unknown_type.rcode", "Replace flot with float")]
    [InlineData("missing_runner.rcode", "Name the wearer as runner: runs GetActiveUserSelf()")]
    public void AQuickFixClearsTheFinding(string fixture, string title)
    {
        using var server = Start();
        var path = Path.Combine(RepositoryPaths.CheckFixtures, fixture);
        var uri = new Uri(path).AbsoluteUri;
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        server.Open(uri, text);
        FixAndRecheck(server, uri, text, title);
        Assert.Equal(0, server.Exit());
    }

    [Theory]
    [InlineData("object Thing {\n  ReferenceField<int>\n}\n", "Replace ReferenceField with ValueField")]
    [InlineData("object Thing {\n  ValueField<Slot>\n}\n", "Replace ValueField with ReferenceField")]
    [InlineData("object Thing as thing {\n  var Thing/Same: bool = false\n  graph Compare {\n    runs HostUser()\n    let same = ValueEquals<Slot>(A = @thing, B = @thing)\n    when ButtonEvents().Pressed { $Thing/Same := same }\n  }\n}\n",
        "Replace ValueEquals with ObjectEquals")]
    [InlineData("object Tabs {\n  RectTransform\n  Button as tab { ColorDrivers = [{ NormalColor = colorX(1, 1, 1, 1, sRGB) }] }\n  BooleanValueDriver<colorX> { TargetField = @tab.ColorDrivers[0].NormalColour }\n}\n",
        "Replace NormalColour with NormalColor")]
    public void AQuickFixInWrittenTextClearsTheFinding(string text, string title)
    {
        using var server = Start();
        const string uri = "file:///twin.rcode";
        server.Open(uri, text);
        FixAndRecheck(server, uri, text, title);
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void AMisspelledMemberOfAReferenceIsFixedWhereTheMessageNamesIt()
    {
        const string text = "object Thing {\n  BoxMesh as mesh\n  ValueCopy<float3> { Source = @mesh.Sise }\n}\n";
        using var server = Start();
        const string uri = "file:///reference.rcode";
        server.Open(uri, text);
        var fixedText = FixAndRecheck(server, uri, text, "Replace Sise with Size");
        Assert.Contains("@mesh.Size }", fixedText);
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void SemanticTokensSayWhatEachWordIs()
    {
        using var server = Start();
        const string uri = "file:///door.rcode";
        server.Open(uri, Door);
        var data = server.Request("textDocument/semanticTokens/full", Document(uri))!["data"]!.AsArray().Select(item => item!.GetValue<int>()).ToList();
        string[] legend = ["namespace", "type", "function", "parameter", "variable", "property", "enumMember", "keyword", "string", "number", "operator", "comment"];
        var tokens = new Dictionary<(int Line, int Character), (string Kind, bool Declaration, int Length)>();
        var line = 0;
        var character = 0;
        for (var at = 0; at < data.Count; at += 5)
        {
            line += data[at];
            character = data[at] == 0 ? character + data[at + 1] : data[at + 1];
            tokens[(line, character)] = (legend[data[at + 3]], data[at + 4] == 1, data[at + 2]);
        }

        string KindAt(string word, int occurrence = 0) => tokens.TryGetValue(Find(Door, word, occurrence), out var token) ? token.Kind : "none";
        Assert.Equal("comment", KindAt("// A door"));
        Assert.Equal("keyword", KindAt("object"));
        Assert.Equal("type", KindAt("BoxMesh"));
        Assert.Equal("property", KindAt("Size"));
        Assert.Equal("type", KindAt("float3"));
        Assert.Equal("number", KindAt("0.05"));
        Assert.Equal("enumMember", KindAt("sRGB"));
        Assert.Equal("variable", KindAt("press", 1));
        Assert.Equal("function", KindAt("ButtonEvents"));
        Assert.Equal("parameter", KindAt("Button = "));
        Assert.Equal("property", KindAt("Pressed"));
        Assert.Equal("variable", KindAt("Door/IsOpen", 1));
        Assert.True(tokens[Find(Door, "panel_mesh")].Declaration);
        Assert.False(tokens[Find(Door, "panel_mesh", 1)].Declaration);
        Assert.Equal("\"Sliding Door\"".Length, tokens[Find(Door, "\"Sliding Door\"")].Length);
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void TypeColoursAreTheEnginesLiftedForTheBackground()
    {
        using var server = Start();
        const string uri = "file:///door.rcode";
        server.Open(uri, Door);
        var colors = server.Request("resoniteCode/typeColors", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["background"] = "#1e1e1e",
        })!["colors"]!.AsArray();

        JsonNode ColorAt(string word, int occurrence = 0, int offset = 0)
        {
            var (line, character) = Find(Door, word, occurrence, offset);
            return colors.Single(color => color!["range"]!["start"]!["line"]!.GetValue<int>() == line && color["range"]!["start"]!["character"]!.GetValue<int>() == character)!;
        }

        var boolean = ColorAt("bool");
        Assert.Equal("bool", boolean["type"]!.GetValue<string>());
        Assert.Equal("#4d4d4d", boolean["engineColor"]!.GetValue<string>());
        Assert.NotEqual("#4d4d4d", boolean["color"]!.GetValue<string>());
        Assert.Equal("#00bfbf", ColorAt("float3>", 0)["engineColor"]!.GetValue<string>());
        Assert.Equal("float", ColorAt("float3(1, 2", 0, 7)["type"]!.GetValue<string>());
        Assert.Equal("int", ColorAt("Speed = 6", 0, 8)["type"]!.GetValue<string>());
        Assert.Equal("bool", ColorAt("false")["type"]!.GetValue<string>());
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void ATypeOtherThanAPrimitiveTakesTheHueOfItsEngineName()
    {
        const string text = "graph G {\n  in target: IButton\n  in field: ValueField<bool>\n  let label = \"Door\"\n}\n";
        using var server = Start();
        const string uri = "file:///hue.rcode";
        server.Open(uri, text);
        var colors = server.Request("resoniteCode/typeColors", Document(uri))!["colors"]!.AsArray();
        string EngineColor(int line, string type) => colors.Single(color => color!["range"]!["start"]!["line"]!.GetValue<int>() == line && color["type"]!.GetValue<string>() == type)!["engineColor"]!.GetValue<string>();
        Assert.Equal(Resonite.Code.LanguageServer.TypeColors.Of("IButton").Hex, EngineColor(1, "IButton"));
        Assert.Equal(Resonite.Code.LanguageServer.TypeColors.Of("ValueField", "ValueField`1").Hex, EngineColor(2, "ValueField"));
        Assert.NotEqual(Resonite.Code.LanguageServer.TypeColors.Of("ValueField").Hex, EngineColor(2, "ValueField"));
        Assert.Equal("#4d4d4d", EngineColor(2, "bool"));
        Assert.Equal("#a31515", EngineColor(3, "string"));
        Assert.Equal(0, server.Exit());
    }

    [Fact]
    public void TheNewFeaturesAreAnnouncedInTheCapabilities()
    {
        using var server = new LanguageServerProcess();
        var capabilities = server.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject(), ["initializationOptions"] = new JsonObject { ["catalog"] = RepositoryPaths.TestCatalogPath } })!["capabilities"]!;
        foreach (var name in new[] { "signatureHelpProvider", "definitionProvider", "referencesProvider", "renameProvider", "documentSymbolProvider", "foldingRangeProvider", "codeActionProvider", "semanticTokensProvider" })
            Assert.True(capabilities[name] is not null, $"{name} is not announced");
        Assert.True(capabilities["experimental"]!["typeColorsProvider"]!.GetValue<bool>());
        Assert.Equal(0, server.Exit());
    }
}
