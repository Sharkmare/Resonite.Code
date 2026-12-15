using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Syntax;

namespace Resonite.Code.Cli;

public static class Program
{
    public const int Clean = 0;
    public const int FoundErrors = 1;
    public const int Misuse = 2;
    public const string CatalogVariable = "RESONITE_CODE_CATALOG";

    private const string Usage = """
        usage:
          resonite-code check FILE... [--catalog CATALOG.json] [--modules FILE]... [--json]
          resonite-code parse FILE

        check  reads each file against the catalog and prints its findings. The catalog is --catalog,
               or the file the RESONITE_CODE_CATALOG environment variable names. --modules adds a file
               whose modules every checked file may use. Exit 0: no errors; 1: errors; 2: misuse.
        parse  reads a file and reports whether it parses. Exit 0: it parses; 1: it does not.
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
                _ => throw new UsageException($"unknown command {arguments[0]}"),
            };
        }
        catch (UsageException exception)
        {
            errors.WriteLine($"resonite-code: {exception.Message}");
            errors.WriteLine(Usage);
            return Misuse;
        }
        catch (Exception exception) when (exception is CatalogException or IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            errors.WriteLine($"resonite-code: {exception.Message}");
            return Misuse;
        }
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
                    ["findings"] = new JsonArray(result.Findings.Select(finding => (JsonNode)new JsonObject
                    {
                        ["code"] = finding.Code,
                        ["severity"] = finding.Severity == Severity.Error ? "error" : "warning",
                        ["line"] = finding.Position.Line,
                        ["column"] = finding.Position.Column,
                        ["message"] = finding.Message,
                    }).ToArray()),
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

    private sealed class UsageException(string message) : Exception(message);
}
