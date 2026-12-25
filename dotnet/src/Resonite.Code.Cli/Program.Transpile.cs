using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.Catalogs;
using Resonite.Code.Checking;
using Resonite.Code.Python;
using Resonite.Code.Syntax;
using Resonite.Code.TypeScript;

namespace Resonite.Code.Cli;

public static partial class Program
{
    private static int RunTranspile(string[] arguments, TextWriter output)
    {
        string? file = null;
        string? outPath = null;
        string? catalogPath = null;
        var moduleFiles = new List<string>();
        var json = false;
        for (var index = 0; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--out":
                    outPath = Value(arguments, ref index);
                    break;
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
                    if (file is not null)
                        throw new UsageException("transpile takes one file");
                    file = arguments[index];
                    break;
            }
        }

        if (file is null)
            throw new UsageException("transpile takes one file");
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

        var result = Path.GetExtension(file).Equals(".py", StringComparison.OrdinalIgnoreCase)
            ? PythonCheck.Check(ReadSource(file), catalog, library)
            : TypeScriptCheck.Check(ReadSource(file), catalog, library);
        outPath ??= Path.ChangeExtension(file, ".rcode");
        if (result.Transpiled.Succeeded)
            File.WriteAllText(outPath, result.Transpiled.Rcode, new System.Text.UTF8Encoding(false));

        if (json)
        {
            var report = new JsonObject
            {
                ["file"] = file,
                ["rcode"] = result.Transpiled.Succeeded ? outPath : null,
                ["findings"] = new JsonArray(result.Findings.Select(finding => (JsonNode)new JsonObject
                {
                    ["code"] = finding.Code,
                    ["severity"] = finding.Severity == Severity.Error ? "error" : "warning",
                    ["line"] = finding.Position.Line,
                    ["column"] = finding.Position.Column,
                    ["message"] = finding.Message,
                    ["from"] = finding.FromChecker ? "check" : "transpile",
                }).ToArray()),
            };
            output.WriteLine(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return result.HasErrors ? FoundErrors : Clean;
        }

        foreach (var finding in result.Findings)
            output.WriteLine($"{file}:{finding}");
        var errorCount = result.Findings.Count(finding => finding.Severity == Severity.Error);
        output.WriteLine(result.Transpiled.Succeeded
            ? $"{file}: wrote {outPath}; {errorCount} error(s), {result.Findings.Count - errorCount} warning(s)"
            : $"{file}: refused, nothing written; {errorCount} error(s)");
        return result.HasErrors ? FoundErrors : Clean;
    }
}
