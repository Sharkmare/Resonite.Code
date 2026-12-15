using System.Reflection;
using System.Reflection.Emit;

namespace Resonite.Code.CatalogGenerator;

/// <summary>A component the engine adds to the slot on attach, with When: missing, always or conditional.</summary>
internal sealed record AttachedComponent(Type Component, string When);

/// <summary>Reads what OnAttach, OnAwake, OnStart and the methods they call add to the component's own slot.</summary>
internal sealed class AttachReader(IlReader il, Func<string, Type?> resolve)
{
    public const string WhenMissing = "missing";
    public const string Always = "always";
    public const string Conditional = "conditional";
    private const string AttachMethod = "AttachComponent";
    private const string GetOrAttachMethod = "GetComponentOrAttach";
    private const string SlotGetter = "get_Slot";
    private const int MaximumDepth = 6;
    private static readonly string[] Lifecycle = ["OnAttach", "OnAwake", "OnStart"];
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // Between `base.Slot` and the call: constants, and the cached lambda of a filter or beforeAttach.
    private static readonly HashSet<short> ArgumentLoads =
    [
        OpCodes.Ldnull.Value, OpCodes.Ldc_I4_0.Value, OpCodes.Ldc_I4_1.Value, OpCodes.Ldsfld.Value, OpCodes.Dup.Value,
        OpCodes.Brtrue.Value, OpCodes.Brtrue_S.Value, OpCodes.Pop.Value, OpCodes.Ldftn.Value, OpCodes.Newobj.Value,
        OpCodes.Stsfld.Value, OpCodes.Ldarg_0.Value,
    ];

    private static readonly HashSet<short> ConstantArguments = [OpCodes.Ldnull.Value, OpCodes.Ldc_I4_0.Value, OpCodes.Ldc_I4_1.Value];

    public IReadOnlyList<AttachedComponent> Read(Type component)
    {
        var chain = new List<Type>();
        for (var type = component; type is not null && type.FullName != typeof(object).FullName; type = type.BaseType)
            chain.Add(type);
        var found = new List<AttachedComponent>();
        var visited = new HashSet<(Type, string, bool)>();
        foreach (var name in Lifecycle)
            foreach (var method in Declarations(chain, name, 0))
                Walk(method, chain, conditional: false, depth: 0, found, visited);
        return found
            .GroupBy(attached => attached.Component.FullName)
            .Select(group => group.FirstOrDefault(attached => attached.When == Always)
                ?? group.FirstOrDefault(attached => attached.When == WhenMissing) ?? group.First())
            .ToList();
    }

    private void Walk(MethodBase method, List<Type> chain, bool conditional, int depth, List<AttachedComponent> found, HashSet<(Type, string, bool)> visited)
    {
        if (depth > MaximumDepth || !visited.Add((method.DeclaringType!, method.Name, conditional)) || il.Read(method) is not { } body)
            return;
        var declaringIndex = chain.FindIndex(type => type == method.DeclaringType);
        for (var index = 0; index < body.Count; index++)
        {
            var instruction = body[index];
            // A lambda (RunSynchronously, an event handler) runs later or never, so what it adds is conditional.
            if (instruction.Code == OpCodes.Ldftn && instruction.Name is { } lambda)
            {
                foreach (var callee in Declarations(chain, lambda, 0))
                    Walk(callee, chain, conditional: true, depth + 1, found, visited);
                continue;
            }

            if (instruction.Code.FlowControl != FlowControl.Call || instruction.Name is not { } name)
                continue;
            var underCondition = conditional || UnderCondition(body, index);
            if (name is AttachMethod or GetOrAttachMethod)
            {
                if (OwnSlotCall(body, index) is not { } filtered || il.MethodTypeArguments(method, instruction.Token, resolve) is not [var added])
                    continue;
                var when = underCondition || (name == GetOrAttachMethod && filtered) ? Conditional : name == AttachMethod ? Always : WhenMissing;
                found.Add(new AttachedComponent(added, when));
                continue;
            }

            // `base.OnAttach()` binds to the next declaration up, a virtual call to the most derived.
            var from = instruction.Code == OpCodes.Call && name == method.Name ? declaringIndex + 1
                : instruction.Code == OpCodes.Call ? Math.Max(declaringIndex, 0) : 0;
            foreach (var callee in Declarations(chain, name, from))
                Walk(callee, chain, underCondition, depth + 1, found, visited);
        }
    }

    /// <summary>The declarations of a method name on the first type from `from` up the chain that declares one.</summary>
    private static IEnumerable<MethodBase> Declarations(List<Type> chain, string name, int from)
    {
        for (var index = Math.Max(from, 0); index < chain.Count; index++)
        {
            var methods = chain[index].GetMethods(Declared).Where(method => method.Name == name && !method.IsAbstract).ToList();
            if (methods.Count > 0)
                return methods;
        }

        return [];
    }

    /// <summary>Null off `base.Slot`, else whether a non-constant argument (a filter) was passed.</summary>
    private static bool? OwnSlotCall(IReadOnlyList<IlInstruction> body, int callIndex)
    {
        var filtered = false;
        for (var index = callIndex - 1; index >= 1; index--)
        {
            var instruction = body[index];
            if (instruction.Name == SlotGetter && instruction.Code.FlowControl == FlowControl.Call)
                return body[index - 1].Code == OpCodes.Ldarg_0 ? filtered : null;
            if (!ArgumentLoads.Contains(instruction.Code.Value))
                return null;
            filtered |= !ConstantArguments.Contains(instruction.Code.Value);
        }

        return null;
    }

    /// <summary>A branch able to skip the call, other than a null test of own state (as EnsureRectTransform has).</summary>
    private static bool UnderCondition(IReadOnlyList<IlInstruction> body, int callIndex)
    {
        var offset = body[callIndex].Offset;
        for (var index = 0; index < callIndex; index++)
        {
            var instruction = body[index];
            var jumpsPast = instruction.Code.FlowControl == FlowControl.Cond_Branch
                && (instruction.Target > offset || instruction.SwitchTargets.Any(target => target > offset));
            if (jumpsPast && !OwnStateNullTest(body, index))
                return true;
        }

        return false;
    }

    private static bool OwnStateNullTest(IReadOnlyList<IlInstruction> body, int branchIndex) =>
        branchIndex >= 2
        && (body[branchIndex].Code == OpCodes.Brtrue || body[branchIndex].Code == OpCodes.Brtrue_S)
        && body[branchIndex - 2].Code == OpCodes.Ldarg_0
        && (body[branchIndex - 1].Code == OpCodes.Ldfld || (body[branchIndex - 1].Code.FlowControl == FlowControl.Call && body[branchIndex - 1].Name?.StartsWith("get_", StringComparison.Ordinal) == true));
}
