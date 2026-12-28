namespace Resonite.Code.Scripting;

public sealed record ScriptWording
{
    public required string ObjectUsage { get; init; }

    public required string PropertiesUsage { get; init; }

    public required Func<string, string> DeclaredTwice { get; init; }

    public required string AddUsage { get; init; }

    public required string MembersUsage { get; init; }

    public string SlotUsage { get; init; } = "slot takes a name string and an optional object of slot properties: x.slot(\"Panel\", { Position: ... })";

    public required string SpaceUsage { get; init; }

    public required string VariableUsage { get; init; }

    public required string ExternalUsage { get; init; }

    public required string GraphUsage { get; init; }

    public required Func<string, string> BodyIsBlock { get; init; }

    public required string FileHolds { get; init; }

    public required Func<string, string> UnboundedLoop { get; init; }

    public required string ReturnTypeUsage { get; init; }

    public required Func<string, string> InputNeedsType { get; init; }

    public required Func<string, string> OptionalInput { get; init; }

    public required string ReturnUsage { get; init; }

    public required string GraphBodyHolds { get; init; }

    public required string InputUsage { get; init; }

    public required string WhenUsage { get; init; }

    public required string DriveUsage { get; init; }

    public required string DriveTarget { get; init; }

    public required string StepName { get; init; }

    public required string NamedStep { get; init; }

    public required string FireUsage { get; init; }

    public required string ViaUsage { get; init; }

    public required string OutputBlocksUsage { get; init; }

    public required Func<string, string> OutputBlockUsage { get; init; }

    public required string ForUsage { get; init; }

    public required Func<string, string> ConstWrite { get; init; }

    public required string WriteTargetUsage { get; init; }

    public required Func<string, string, string> GraphOutsideInput { get; init; }

    public required string VariableByPath { get; init; }

    public required string TypeOfUsage { get; init; }

    public required string FunctionValue { get; init; }

    public required string ComputedPath { get; init; }

    public required string MapEntry { get; init; }

    public required string NewUsage { get; init; }

    public required string MethodCall { get; init; }
}
