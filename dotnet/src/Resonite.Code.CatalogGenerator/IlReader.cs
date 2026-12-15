using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Resonite.Code.CatalogGenerator;

// One IL instruction, its operand resolved to a name where it names something: a string for ldstr, a member's
// name for a field or method token, the target offset for a branch.
internal sealed record IlInstruction(int Offset, OpCode Code, string? Name, int? Target, IReadOnlyList<int> SwitchTargets);

// Decodes method bodies with System.Reflection.Metadata straight from the assembly files, so no engine code runs.
internal sealed class IlReader : IDisposable
{
    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(code => code.Value);

    private readonly Dictionary<string, PEReader> _files = new(StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        foreach (var file in _files.Values)
            file.Dispose();
    }

    public IReadOnlyList<IlInstruction>? Read(MethodBase method)
    {
        var path = method.Module.Assembly.Location;
        if (string.IsNullOrEmpty(path))
            return null;
        if (!_files.TryGetValue(path, out var file))
            _files[path] = file = new PEReader(File.OpenRead(path));
        var metadata = file.GetMetadataReader();
        var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(method.MetadataToken);
        var definition = metadata.GetMethodDefinition(handle);
        if (definition.RelativeVirtualAddress == 0)
            return null;
        var body = file.GetMethodBody(definition.RelativeVirtualAddress);
        return Decode(body.GetILReader(), metadata);
    }

    private static List<IlInstruction> Decode(BlobReader il, MetadataReader metadata)
    {
        var instructions = new List<IlInstruction>();
        while (il.RemainingBytes > 0)
        {
            var offset = il.Offset;
            short value = il.ReadByte();
            if (value == 0xFE)
                value = (short)(0xFE00 | il.ReadByte());
            var code = OpCodesByValue[value];
            string? name = null;
            int? target = null;
            var switchTargets = new List<int>();
            switch (code.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                    var shortJump = il.ReadSByte();
                    target = il.Offset + shortJump;
                    break;
                case OperandType.InlineBrTarget:
                    var jump = il.ReadInt32();
                    target = il.Offset + jump;
                    break;
                case OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    il.ReadByte();
                    break;
                case OperandType.InlineVar:
                    il.ReadInt16();
                    break;
                case OperandType.InlineI or OperandType.ShortInlineR or OperandType.InlineSig:
                    il.ReadInt32();
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    il.ReadInt64();
                    break;
                case OperandType.InlineString:
                    name = metadata.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xFFFFFF));
                    break;
                case OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType:
                    name = MemberName(metadata, MetadataTokens.EntityHandle(il.ReadInt32()));
                    break;
                case OperandType.InlineSwitch:
                    var count = il.ReadInt32();
                    var jumps = Enumerable.Range(0, count).Select(_ => il.ReadInt32()).ToList();
                    switchTargets.AddRange(jumps.Select(relative => il.Offset + relative));
                    break;
                default:
                    throw new InvalidOperationException($"IL operand {code.OperandType} is not decoded");
            }

            instructions.Add(new IlInstruction(offset, code, name, target, switchTargets));
        }

        return instructions;
    }

    private static string? MemberName(MetadataReader metadata, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.FieldDefinition => metadata.GetString(metadata.GetFieldDefinition((FieldDefinitionHandle)handle).Name),
        HandleKind.MethodDefinition => metadata.GetString(metadata.GetMethodDefinition((MethodDefinitionHandle)handle).Name),
        HandleKind.MemberReference => metadata.GetString(metadata.GetMemberReference((MemberReferenceHandle)handle).Name),
        HandleKind.MethodSpecification => MemberName(metadata, metadata.GetMethodSpecification((MethodSpecificationHandle)handle).Method),
        HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)handle).Name),
        HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)handle).Name),
        _ => null,
    };
}
