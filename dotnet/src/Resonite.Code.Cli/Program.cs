using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.CatalogGenerator;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Cli;

public static partial class Program
{
    public const int Clean = 0;
    public const int FoundErrors = 1;
    public const int Misuse = 2;
    public const string CatalogVariable = "RESONITE_CODE_CATALOG";

    private const string Usage = """
        usage:
          resonite-code check FILE... [--catalog CATALOG.json] [--modules FILE]... [--json]
          resonite-code parse FILE
          resonite-code transpile FILE.ts|FILE.py [--out FILE.rcode] [--catalog CATALOG.json] [--modules FILE]... [--json]
          resonite-code ui lower FILE [--out SPEC.json] [--vocabulary VOCABULARY.json]
          resonite-code ui print SPEC.json [--out FILE]
          resonite-code catalog [--resonite DIRECTORY] [--out CATALOG.json]
          resonite-code lsp [--catalog CATALOG.json] [--resonite DIRECTORY]
          resonite-code link sessions [--wait SECONDS]
          resonite-code link push FILE [--parent SLOT] [--session NAME | --port PORT] [--catalog CATALOG.json] [--modules FILE]...
          resonite-code link read SLOT [--prefix PREFIX] [--session NAME | --port PORT] [--catalog CATALOG.json]
          resonite-code link verify FILE [--keep] [--parent SLOT] [--session NAME | --port PORT] [--catalog CATALOG.json] [--modules FILE]...

        check  reads each file against the catalog and prints its findings. The catalog is --catalog,
               or the file the RESONITE_CODE_CATALOG environment variable names. --modules adds a file
               whose modules every checked file may use. Exit 0: no errors; 1: errors; 2: misuse.
        parse  reads a file and reports whether it parses. Exit 0: it parses; 1: it does not.
        transpile
               turns a file of the TypeScript subset (spec/TYPESCRIPT.md), or a .py file of the Python subset
               (spec/PYTHON.md), into Resonite Code, writes it to --out (default: FILE with the .rcode
               extension) and checks it as check does. Refusals and the checker's findings are printed at the
               source line they come from; a refused file writes nothing. Exit 0: no errors; 1: refused or
               errors; 2: misuse.
        ui     lower reads the one ui block of FILE, checks what the text alone decides and writes the UIX spec
               JSON it stands for to --out or standard output, holding the names to --vocabulary or the file the
               RESONITE_CODE_UI_VOCABULARY environment variable names when there is one; print writes a spec JSON as a ui block. Exit 0:
               done; 1: findings or a spec the text cannot hold; 2: misuse.
        catalog
               writes the catalog of a Resonite install: --resonite, else the RESONITE_PATH environment
               variable, else Steam's default folder. It reads the engine assemblies as metadata and runs
               none of them. The catalog goes to --out or standard output, the report of what it left
               out to standard error. Exit 0: written; 2: no install or misuse.
        lsp    serves the Language Server Protocol on standard input and output. The catalog is the client's
               initializationOptions.catalog, else --catalog, else RESONITE_CODE_CATALOG, else one generated
               from the install as catalog finds it; with none, only syntax is checked.
        link   talks to a running Resonite session over ResoniteLink. sessions lists the sessions that announce
               themselves on this machine. push checks FILE and builds each object under --parent (default the
               world root); read prints the slot SLOT as an object in text, --prefix being the one push printed;
               verify pushes FILE, reads each object back, compares it with the text and each graph with the
               nodes pushed, prints every difference and removes the object unless --keep.
               The session is the only one announcing, else --session NAME; --port skips listening. The
               catalog is --catalog, else RESONITE_CODE_CATALOG, else one generated from the install.
               Exit 0: done; 1: the check or the session refused it, or verify found a difference; 2: misuse
               or no session.
        """;

    public static int Main(string[] arguments) => Run(arguments, Console.Out, Console.Error);

    public static int Run(string[] arguments, TextWriter output, TextWriter errors)
    {
        if (arguments.Length == 0 || arguments[0] is "-h" or "--help")
        {
            (arguments.Length == 0 ? errors : output).WriteLine(Usage);
            return arguments.Length == 0 ? Misuse : Clean;
        }

        try
        {
            return arguments[0] switch
            {
                "check" => RunCheck(arguments[1..], output),
                "parse" => RunParse(arguments[1..], output),
                "transpile" => RunTranspile(arguments[1..], output),
                "catalog" => RunCatalog(arguments[1..], output, errors),
                "lsp" => RunLanguageServer(arguments[1..], errors),
                "link" => RunLink(arguments[1..], output, errors),
                "ui" => RunUi(arguments[1..], output),
                _ => throw new UsageException($"unknown command {arguments[0]}"),
            };
        }
        catch (UsageException exception)
        {
            errors.WriteLine($"resonite-code: {exception.Message}");
            errors.WriteLine(Usage);
            return Misuse;
        }
        catch (Exception exception) when (exception is CatalogException or EngineInstallException or IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            errors.WriteLine($"resonite-code: {exception.Message}");
            return Misuse;
        }
    }

    private static List<ModuleDeclaration> LoadModules(IEnumerable<string> moduleFiles)
    {
        var library = new List<ModuleDeclaration>();
        foreach (var moduleFile in moduleFiles)
        {
            try
            {
                library.AddRange(Parser.Parse(ReadSource(moduleFile)).Modules);
            }
            catch (SyntaxException exception)
            {
                throw new UsageException($"the module file {moduleFile} does not parse: {exception.Position}: {exception.Message}");
            }
        }

        return library;
    }

    private static JsonObject FindingJson(string code, Severity severity, int line, int column, string message) => new()
    {
        ["code"] = code,
        ["severity"] = severity == Severity.Error ? "error" : "warning",
        ["line"] = line,
        ["column"] = column,
        ["message"] = message,
    };

    private static Catalog GeneratedCatalog(string directory)
    {
        using var install = EngineInstall.Open(directory);
        return Catalog.Parse(Resonite.Code.CatalogGenerator.CatalogGenerator.Serialize(Resonite.Code.CatalogGenerator.CatalogGenerator.Generate(install).Catalog));
    }

    private static int RunCatalog(string[] arguments, TextWriter output, TextWriter errors)
    {
        string? requested = null;
        string? outPath = null;
        for (var index = 0; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--resonite":
                    requested = Value(arguments, ref index);
                    break;
                case "--out":
                    outPath = Value(arguments, ref index);
                    break;
                default:
                    throw new UsageException($"unknown argument {arguments[index]}");
            }
        }

        var directory = EngineInstall.FindDirectory(requested)
            ?? throw new UsageException(requested is null
                ? $"no Resonite install found: pass --resonite or set {EngineInstall.DirectoryVariable}"
                : $"{requested} holds no FrooxEngine.dll");
        using var install = EngineInstall.Open(directory);
        var (catalog, report) = Resonite.Code.CatalogGenerator.CatalogGenerator.Generate(install);
        var text = Resonite.Code.CatalogGenerator.CatalogGenerator.Serialize(catalog);
        if (outPath is null)
            output.Write(text);
        else
            File.WriteAllText(outPath, text, new System.Text.UTF8Encoding(false));
        errors.WriteLine($"resonite-code catalog: {directory}, engine {install.EngineVersion}");
        foreach (var line in report.Lines())
            errors.WriteLine(line);
        return Clean;
    }

    private static int RunLanguageServer(string[] arguments, TextWriter errors)
    {
        string? catalogPath = null;
        string? requested = null;
        for (var index = 0; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--catalog":
                    catalogPath = Value(arguments, ref index);
                    break;
                case "--resonite":
                    requested = Value(arguments, ref index);
                    break;
                default:
                    throw new UsageException($"unknown argument {arguments[index]}");
            }
        }

        Catalog? LoadCatalog(JsonObject? options)
        {
            var path = options?["catalog"]?.GetValue<string>() ?? catalogPath ?? Environment.GetEnvironmentVariable(CatalogVariable);
            try
            {
                if (!string.IsNullOrEmpty(path))
                    return Catalog.Load(path);
                if (EngineInstall.FindDirectory(requested) is not { } directory)
                    return null;
                return GeneratedCatalog(directory);
            }
            catch (Exception exception) when (exception is CatalogException or EngineInstallException or IOException or UnauthorizedAccessException)
            {
                errors.WriteLine($"resonite-code lsp: {exception.Message}; checking syntax only");
                return null;
            }
        }

        var stream = new Resonite.Code.LanguageServer.MessageStream(Console.OpenStandardInput(), Console.OpenStandardOutput());
        return new Resonite.Code.LanguageServer.Server(stream, LoadCatalog) { Log = errors }.Run();
    }

    private static int RunParse(string[] arguments, TextWriter output)
    {
        if (arguments.Length != 1)
            throw new UsageException("parse takes one file");
        try
        {
            var file = Parser.Parse(ReadSource(arguments[0]));
            output.WriteLine($"{arguments[0]}: {file.Objects.Count} object(s), {file.Graphs.Count} graph(s), {file.Modules.Count} module(s)");
            return Clean;
        }
        catch (SyntaxException exception)
        {
            output.WriteLine($"{arguments[0]}:{exception.Position}: error syntax: {exception.Message}");
            return FoundErrors;
        }
    }

    private static int RunCheck(string[] arguments, TextWriter output)
    {
        var files = new List<string>();
        var moduleFiles = new List<string>();
        string? catalogPath = null;
        var json = false;
        for (var index = 0; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--catalog":
                    catalogPath = Value(arguments, ref index);
                    break;
                case "--modules":
                    moduleFiles.Add(Value(arguments, ref index));
                    break;
                case "--json":
                    json = true;
                    break;
                case var option when option.StartsWith("--", StringComparison.Ordinal):
                    throw new UsageException($"unknown option {option}");
                default:
                    files.Add(arguments[index]);
                    break;
            }
        }

        if (files.Count == 0)
            throw new UsageException("check takes at least one file");
        catalogPath ??= Environment.GetEnvironmentVariable(CatalogVariable);
        if (string.IsNullOrEmpty(catalogPath))
            throw new UsageException($"no catalog: pass --catalog or set {CatalogVariable}");
        var catalog = Catalog.Load(catalogPath);

        var library = LoadModules(moduleFiles);

        var anyErrors = false;
        var report = new JsonArray();
        foreach (var path in files)
        {
            var result = Checker.Check(ReadSource(path), catalog, library);
            anyErrors |= result.HasErrors;
            if (json)
            {
                report.Add(new JsonObject
                {
                    ["file"] = path,
                    ["findings"] = new JsonArray(result.Findings.Select(finding => (JsonNode)FindingJson(finding.Code, finding.Severity, finding.Position.Line, finding.Position.Column, finding.Message)).ToArray()),
                });
                continue;
            }

            foreach (var finding in result.Findings)
                output.WriteLine($"{path}:{finding}");
            var errorCount = result.Findings.Count(finding => finding.Severity == Severity.Error);
            output.WriteLine($"{path}: {errorCount} error(s), {result.Findings.Count - errorCount} warning(s)");
        }

        if (json)
            output.WriteLine(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return anyErrors ? FoundErrors : Clean;
    }

    // GetString keeps a byte order mark as U+FEFF, so the lexer can refuse it.
    private static string ReadSource(string path) => new System.Text.UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));

    private static string Value(string[] arguments, ref int index)
    {
        if (index + 1 >= arguments.Length)
            throw new UsageException($"{arguments[index]} takes a value");
        return arguments[++index];
    }

    internal sealed class UsageException(string message) : Exception(message);
}
