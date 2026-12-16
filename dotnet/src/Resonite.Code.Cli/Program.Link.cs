using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.CatalogGenerator;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Link;
using Resonite.Code.Syntax;

namespace Resonite.Code.Cli;

public static partial class Program
{
    private const string WorldRoot = "Root";

    private static int RunLink(string[] arguments, TextWriter output, TextWriter errors)
    {
        if (arguments.Length == 0)
            throw new UsageException("link takes sessions, push, read, verify or edit");
        var options = LinkOptions.Parse(arguments[1..]);
        try
        {
            return arguments[0] switch
            {
                "sessions" => ListSessions(options, output),
                "push" => Push(options, output, errors),
                "read" => Read(options, output),
                "verify" => Verify(options, output, errors),
                "edit" => Edit(options, output, errors),
                _ => throw new UsageException($"unknown link command {arguments[0]}"),
            };
        }
        catch (LinkException exception)
        {
            errors.WriteLine($"resonite-code link: {exception.Message}");
            return FoundErrors;
        }
        catch (Exception exception) when (exception is System.Net.WebSockets.WebSocketException or System.Net.Sockets.SocketException or TimeoutException)
        {
            errors.WriteLine($"resonite-code link: no ResoniteLink answer: {exception.Message}");
            return Misuse;
        }
    }

    private static int ListSessions(LinkOptions options, TextWriter output)
    {
        if (options.Positional.Count > 0)
            throw new UsageException("link sessions takes no file");
        var sessions = SessionFinder.Listen(options.Wait, null, options.Wait, CancellationToken.None).GetAwaiter().GetResult();
        foreach (var session in sessions)
            output.WriteLine($"{session.Name}\tport {session.Port}\t{session.Id}");
        output.WriteLine($"{sessions.Count} session(s) heard in {options.Wait.TotalSeconds:0.#} s");
        return Clean;
    }

    private static int Push(LinkOptions options, TextWriter output, TextWriter errors)
    {
        if (options.Positional.Count != 1)
            throw new UsageException("link push takes one file");
        var catalog = LinkCatalog(options);
        var library = options.ModuleFiles.SelectMany(file => Parser.Parse(ReadSource(file)).Modules).ToList();
        var result = Checker.Check(ReadSource(options.Positional[0]), catalog, library);
        foreach (var finding in result.Findings)
            output.WriteLine($"{options.Positional[0]}:{finding}");
        if (result.HasErrors)
        {
            errors.WriteLine("resonite-code link: the file has errors and was not pushed");
            return FoundErrors;
        }

        var plans = Plans(result, catalog, options);
        using var client = Connect(options, errors);
        foreach (var (model, prefix, plan) in plans)
        {
            var pushed = client.Push(plan).GetAwaiter().GetResult();
            output.WriteLine($"pushed object {model.Declaration.Name}: slot {pushed.RootId}, prefix {prefix}, {pushed.Operations} operation(s), {pushed.DeferredMembers} deferred member(s)");
            foreach (var graph in pushed.SkippedGraphs)
                errors.WriteLine($"resonite-code link: graph {graph} was not pushed");
        }

        return Clean;
    }

    /// <summary>Reads each pushed object back, since only the engine's own copy proves the push matched the text.</summary>
    private static int Verify(LinkOptions options, TextWriter output, TextWriter errors)
    {
        if (options.Positional.Count != 1)
            throw new UsageException("link verify takes one file");
        var catalog = LinkCatalog(options);
        var library = options.ModuleFiles.SelectMany(file => Parser.Parse(ReadSource(file)).Modules).ToList();
        var result = Checker.Check(ReadSource(options.Positional[0]), catalog, library);
        if (result.HasErrors)
        {
            foreach (var finding in result.Findings)
                output.WriteLine($"{options.Positional[0]}:{finding}");
            errors.WriteLine("resonite-code link: the file has errors and was not pushed");
            return FoundErrors;
        }

        var plans = Plans(result, catalog, options);
        using var client = Connect(options, errors);
        var failed = false;
        foreach (var (model, prefix, plan) in plans)
        {
            var pushed = client.Push(plan).GetAwaiter().GetResult();
            var graphs = plan.Graphs ?? [];
            try
            {
                var slot = client.ReadSlotJson(pushed.RootId).GetAwaiter().GetResult();
                var graphSlots = graphs.Select(graph => graph.SlotId).ToHashSet(StringComparer.Ordinal);
                var text = ObjectReader.Read(PushVerification.WithoutSlots(slot, graphSlots), catalog, prefix);
                var readBack = Checker.Check(text, catalog, library);
                var differences = readBack.Objects.Count == 1
                    ? PushVerification.Differences(model, readBack.Objects[0], catalog).ToList()
                    : [$"the read-back text holds {readBack.Objects.Count} objects"];
                var nodes = 0;
                foreach (var graph in graphs)
                {
                    nodes += graph.Nodes.Count;
                    differences.AddRange(PushVerification.GraphDifferences(graph, client.ReadSlotJson(graph.SlotId).GetAwaiter().GetResult()));
                }

                output.WriteLine($"verified object {model.Declaration.Name}: slot {pushed.RootId}, {pushed.Operations} operation(s), "
                    + $"{graphs.Count} graph(s) with {nodes} node(s), {pushed.SkippedGraphs.Count} graph(s) not pushed, {differences.Count} difference(s)");
                foreach (var difference in differences)
                    output.WriteLine("  " + difference);
                failed |= differences.Count > 0 || pushed.SkippedGraphs.Count > 0;
            }
            finally
            {
                if (!options.Keep)
                    client.RemoveSlot(pushed.RootId).GetAwaiter().GetResult();
            }
        }

        return failed ? FoundErrors : Clean;
    }

    /// <summary>Plans are built before anything is sent, so a refused member stops the whole file.</summary>
    private static List<(ObjectModel Model, string Prefix, PushPlan Plan)> Plans(CheckResult result, Catalog catalog, LinkOptions options) =>
        result.Objects.Select(model =>
        {
            var prefix = ObjectPush.NewPrefix();
            return (model, prefix, ObjectPush.Build(model, catalog, options.Parent ?? WorldRoot, prefix, result));
        }).ToList();

    /// <summary>Applies a file's changes to a pushed object in place, keeping the IDs it leaves alone.</summary>
    private static int Edit(LinkOptions options, TextWriter output, TextWriter errors)
    {
        if (options.Positional.Count != 2)
            throw new UsageException("link edit takes a slot id and a file");
        var catalog = LinkCatalog(options);
        var library = options.ModuleFiles.SelectMany(file => Parser.Parse(ReadSource(file)).Modules).ToList();
        var result = Checker.Check(ReadSource(options.Positional[1]), catalog, library);
        foreach (var finding in result.Findings)
            output.WriteLine($"{options.Positional[1]}:{finding}");
        if (result.HasErrors)
        {
            errors.WriteLine("resonite-code link: the file has errors and was not applied");
            return FoundErrors;
        }

        using var client = Connect(options, errors);
        var edit = client.Edit(options.Positional[0], result, catalog, options.Prefix).GetAwaiter().GetResult();
        output.WriteLine($"edited slot {options.Positional[0]}: {edit.NodesKept} node(s) kept, {edit.NodesAdded} added, {edit.NodesRemoved} removed, {edit.MembersUpdated} member(s) written");
        return Clean;
    }

    private static int Read(LinkOptions options, TextWriter output)
    {
        if (options.Positional.Count != 1)
            throw new UsageException("link read takes one slot id");
        var catalog = LinkCatalog(options);
        using var client = Connect(options, TextWriter.Null);
        var slot = client.ReadSlotJson(options.Positional[0]).GetAwaiter().GetResult();
        output.Write(ObjectReader.Read(slot, catalog, options.Prefix));
        return Clean;
    }

    private static LinkClient Connect(LinkOptions options, TextWriter errors)
    {
        var port = options.Port;
        if (port is null)
        {
            var sessions = SessionFinder.Listen(options.Wait, options.Session, TimeSpan.FromMilliseconds(300), CancellationToken.None).GetAwaiter().GetResult();
            var (session, problem) = SessionFinder.Choose(sessions, options.Session);
            if (session is null)
                throw new UsageException(problem!);
            errors.WriteLine($"resonite-code link: session '{session.Name}' on port {session.Port}");
            port = session.Port;
        }

        using var timeout = new CancellationTokenSource(options.Wait);
        return LinkClient.Connect(port.Value, timeout.Token).GetAwaiter().GetResult();
    }

    private static Catalog LinkCatalog(LinkOptions options)
    {
        var path = options.Catalog ?? Environment.GetEnvironmentVariable(CatalogVariable);
        if (!string.IsNullOrEmpty(path))
            return Catalog.Load(path);
        var directory = EngineInstall.FindDirectory(null)
            ?? throw new UsageException($"no catalog: pass --catalog, set {CatalogVariable}, or install Resonite where catalog finds it");
        using var install = EngineInstall.Open(directory);
        return Catalog.Parse(Resonite.Code.CatalogGenerator.CatalogGenerator.Serialize(Resonite.Code.CatalogGenerator.CatalogGenerator.Generate(install).Catalog));
    }

    private sealed class LinkOptions
    {
        public List<string> Positional { get; } = [];

        public List<string> ModuleFiles { get; } = [];

        public string? Catalog { get; private set; }

        public string? Session { get; private set; }

        public int? Port { get; private set; }

        public string? Parent { get; private set; }

        public string? Prefix { get; private set; }

        public bool Keep { get; private set; }

        public TimeSpan Wait { get; private set; } = SessionFinder.DefaultWait;

        public static LinkOptions Parse(string[] arguments)
        {
            var options = new LinkOptions();
            for (var index = 0; index < arguments.Length; index++)
            {
                switch (arguments[index])
                {
                    case "--catalog":
                        options.Catalog = Value(arguments, ref index);
                        break;
                    case "--modules":
                        options.ModuleFiles.Add(Value(arguments, ref index));
                        break;
                    case "--session":
                        options.Session = Value(arguments, ref index);
                        break;
                    case "--port":
                        options.Port = int.TryParse(Value(arguments, ref index), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536
                            ? port
                            : throw new UsageException("--port takes a port number");
                        break;
                    case "--parent":
                        options.Parent = Value(arguments, ref index);
                        break;
                    case "--prefix":
                        options.Prefix = Value(arguments, ref index);
                        break;
                    case "--keep":
                        options.Keep = true;
                        break;
                    case "--wait":
                        options.Wait = double.TryParse(Value(arguments, ref index), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
                            ? TimeSpan.FromSeconds(seconds)
                            : throw new UsageException("--wait takes a number of seconds");
                        break;
                    case var option when option.StartsWith("--", StringComparison.Ordinal):
                        throw new UsageException($"unknown option {option}");
                    default:
                        options.Positional.Add(arguments[index]);
                        break;
                }
            }

            if (options.Session is not null && options.Port is not null)
                throw new UsageException("--session and --port pick the same thing; give one");
            return options;
        }
    }
}
