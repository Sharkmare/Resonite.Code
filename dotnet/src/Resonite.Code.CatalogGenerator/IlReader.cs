using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Resonite.Code.CatalogGenerator;

/// <summary>One IL instruction with its operand resolved to a string, member name or branch target.</summary>
internal sealed record IlInstruction(int Offset, OpCode Code, string? Name, int? Target, IReadOnlyList<int> SwitchTargets, int Token = 0);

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
            var token = 0;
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
                    token = il.ReadInt32();
                    name = MemberName(metadata, MetadataTokens.EntityHandle(token));
                    break;
                case OperandType.InlineSwitch:
                    var count = il.ReadInt32();
                    var jumps = Enumerable.Range(0, count).Select(_ => il.ReadInt32()).ToList();
                    switchTargets.AddRange(jumps.Select(relative => il.Offset + relative));
                    break;
                default:
                    throw new InvalidOperationException($"IL operand {code.OperandType} is not decoded");
            }

            instructions.Add(new IlInstruction(offset, code, name, target, switchTargets, token));
        }

        return instructions;
    }

    /// <summary>A generic call's type arguments, from the instantiation its token names, resolved by full name.</summary>
    public IReadOnlyList<Type>? MethodTypeArguments(MethodBase method, int token, Func<string, Type?> resolve)
    {
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind != HandleKind.MethodSpecification || !_files.TryGetValue(method.Module.Assembly.Location, out var file))
            return null;
        var metadata = file.GetMetadataReader();
        var provider = new TypeResolver(metadata, resolve, method.DeclaringType?.GetGenericArguments() ?? []);
        try
        {
            var arguments = metadata.GetMethodSpecification((MethodSpecificationHandle)handle).DecodeSignature(provider, null);
            return arguments.Any(argument => argument is null) ? null : arguments;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or BadImageFormatException)
        {
            return null;
        }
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

    // Builds each type from its metadata name through the install's own lookup, null when not found.
    private sealed class TypeResolver(MetadataReader metadata, Func<string, Type?> resolve, Type[] typeArguments) : ISignatureTypeProvider<Type, object?>
    {
        public Type GetPrimitiveType(PrimitiveTypeCode typeCode) => resolve("System." + typeCode switch
        {
            PrimitiveTypeCode.TypedReference => "TypedReference",
            PrimitiveTypeCode.IntPtr => "IntPtr",
            PrimitiveTypeCode.UIntPtr => "UIntPtr",
            _ => typeCode.ToString(),
        })!;

        public Type GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => resolve(DefinitionName(handle))!;

        public Type GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => resolve(ReferenceName(handle))!;

        public Type GetGenericInstantiation(Type genericType, ImmutableArray<Type> typeArguments) =>
            genericType is null || typeArguments.Any(argument => argument is null) ? null! : genericType.MakeGenericType([.. typeArguments]);

        public Type GetGenericTypeParameter(object? genericContext, int index) => index < typeArguments.Length ? typeArguments[index] : null!;

        public Type GetGenericMethodParameter(object? genericContext, int index) => null!;

        public Type GetArrayType(Type elementType, ArrayShape shape) => elementType?.MakeArrayType(shape.Rank)!;

        public Type GetSZArrayType(Type elementType) => elementType?.MakeArrayType()!;

        public Type GetByReferenceType(Type elementType) => elementType?.MakeByRefType()!;

        public Type GetPointerType(Type elementType) => elementType?.MakePointerType()!;

        public Type GetPinnedType(Type elementType) => elementType;

        public Type GetModifiedType(Type modifier, Type unmodifiedType, bool isRequired) => unmodifiedType;

        public Type GetFunctionPointerType(MethodSignature<Type> signature) => null!;

        public Type GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        private string DefinitionName(TypeDefinitionHandle handle)
        {
            var definition = metadata.GetTypeDefinition(handle);
            var name = metadata.GetString(definition.Name);
            var declaring = definition.GetDeclaringType();
            return declaring.IsNil ? Qualified(metadata.GetString(definition.Namespace), name) : DefinitionName(declaring) + "+" + name;
        }

        private string ReferenceName(TypeReferenceHandle handle)
        {
            var reference = metadata.GetTypeReference(handle);
            var name = metadata.GetString(reference.Name);
            return reference.ResolutionScope.Kind == HandleKind.TypeReference
                ? ReferenceName((TypeReferenceHandle)reference.ResolutionScope) + "+" + name
                : Qualified(metadata.GetString(reference.Namespace), name);
        }

        private static string Qualified(string space, string name) => space.Length == 0 ? name : space + "." + name;
    }
}
