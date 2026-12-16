using System.Text.Json;
using System.Text.Json.Nodes;
using Resonite.Code.Ui;

namespace Resonite.Code.Cli;

public static partial class Program
{
    private static readonly JsonSerializerOptions SpecOptions = new() { WriteIndented = true };

    private static int RunUi(string[] arguments, TextWriter output)
    {
        if (arguments.Length == 0 || arguments[0] is not ("lower" or "print"))
            throw new UsageException("ui takes lower or print");
        string? file = null;
        string? outPath = null;
        for (var index = 1; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--out":
                    outPath = Value(arguments, ref index);
                    break;
                case var option when option.StartsWith("--", StringComparison.Ordinal):
                    throw new UsageException($"unknown option {option}");
                default:
                    file = file is null ? arguments[index] : throw new UsageException($"ui {arguments[0]} takes one file");
                    break;
            }
        }

        if (file is null)
            throw new UsageException($"ui {arguments[0]} takes one file");
        return arguments[0] == "lower" ? LowerUi(file, outPath, output) : PrintUi(file, outPath, output);
    }

    private static int LowerUi(string file, string? outPath, TextWriter output)
    {
        var result = UiText.Read(ReadSource(file));
        foreach (var finding in result.Findings)
            output.WriteLine($"{file}:{finding}");
        if (result.HasErrors)
            return FoundErrors;
        if (result.Uis.Count != 1)
            throw new UsageException($"ui lower reads a file with one ui block, and {file} has {result.Uis.Count}");
        string json = result.Uis[0].Spec.ToJsonString(SpecOptions);
        if (outPath is null)
            output.WriteLine(json);
        else
            File.WriteAllText(outPath, json + "\n");
        return Clean;
    }

    private static int PrintUi(string file, string? outPath, TextWriter output)
    {
        var spec = JsonNode.Parse(ReadSource(file)) as JsonObject ?? throw new UsageException($"{file} is not a JSON object");
        string text;
        try
        {
            text = UiPrinter.Print(spec);
        }
        catch (UiPrintException exception)
        {
            output.WriteLine($"{file}: {exception.Message}");
            return FoundErrors;
        }

        if (outPath is null)
            output.Write(text);
        else
            File.WriteAllText(outPath, text);
        return Clean;
    }
}
