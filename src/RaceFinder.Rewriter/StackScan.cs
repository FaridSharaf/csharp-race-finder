using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RaceFinder.Rewriter;

/// <summary>
/// Finds which instruction pushed a given argument of a call, by walking back over the straight-line
/// code before it and counting stack slots. Used to name the field behind <c>ref _count</c> in
/// <c>Interlocked.Increment(ref _count)</c>: the argument is pushed by an <c>ldflda</c> or <c>ldsflda</c>.
/// </summary>
public static class StackScan
{
    /// <summary>
    /// The field whose address is the call's first argument, or null when it can't be told
    /// (the address comes from a local, an array element, or across a branch).
    /// </summary>
    public static FieldReference? FirstArgumentField(Instruction call, MethodReference target)
    {
        // Stack slots pushed after the first argument: the other arguments.
        var above = target.Parameters.Count - 1 + (target.HasThis ? 1 : 0);
        for (var i = call.Previous; i is not null; i = i.Previous)
        {
            if (i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw
                || Effect(i) is not var (pop, push))
            {
                return null;
            }

            if (push > 0)
            {
                if (above < push)
                {
                    return i.OpCode.Code is Code.Ldflda or Code.Ldsflda ? (FieldReference)i.Operand : null;
                }

                above -= push;
            }

            above += pop;
        }

        return null;
    }

    private static (int Pop, int Push)? Effect(Instruction i)
    {
        int? pop = i.OpCode.StackBehaviourPop switch
        {
            StackBehaviour.Pop0 => 0,
            StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
            StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8
                or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
            StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8
                or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
            StackBehaviour.Varpop when i.Operand is MethodReference m =>
                m.Parameters.Count + (m.HasThis && i.OpCode.Code != Code.Newobj ? 1 : 0),
            _ => null,
        };

        int? push = i.OpCode.StackBehaviourPush switch
        {
            StackBehaviour.Push0 => 0,
            StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4
                or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
            StackBehaviour.Push1_push1 => 2,
            StackBehaviour.Varpush when i.Operand is MethodReference m =>
                i.OpCode.Code == Code.Newobj || m.ReturnType.MetadataType != MetadataType.Void ? 1 : 0,
            _ => null,
        };

        return pop is int a && push is int b ? (a, b) : null;
    }
}
