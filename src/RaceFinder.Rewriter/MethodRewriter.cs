using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace RaceFinder.Rewriter;

/// <summary>
/// Rewrites one method body: synchronized methods get an explicit lock, and every call that has a
/// hook is replaced by a call to that hook with the site appended.
/// </summary>
public sealed class MethodRewriter(ModuleDefinition module, HookSet hooks)
{
    /// <summary>Counts of what was changed, for the tool's summary line.</summary>
    public int Calls { get; private set; }

    public int Synchronized { get; private set; }

    public List<string> Warnings { get; } = [];

    public void Rewrite(MethodDefinition method)
    {
        if (!method.HasBody)
        {
            return;
        }

        var sites = new Sites(method);
        method.Body.SimplifyMacros();

        if ((method.ImplAttributes & MethodImplAttributes.Synchronized) != 0)
        {
            if (method.DeclaringType.IsValueType && !method.IsStatic)
            {
                Warnings.Add($"{sites.First}: synchronized method on a struct is left as it is");
            }
            else
            {
                WrapInLock(method, sites);
                Synchronized++;
            }
        }

        ReplaceCalls(method, sites);
        method.Body.OptimizeMacros();
    }

    private void ReplaceCalls(MethodDefinition method, Sites sites)
    {
        var il = method.Body.GetILProcessor();
        foreach (var instruction in method.Body.Instructions.ToList())
        {
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt) || instruction.Operand is not MethodReference target)
            {
                continue;
            }

            if (hooks.For(target) is not { } hook)
            {
                continue;
            }

            if (instruction.Previous is { OpCode.Code: Code.Tail } tail)
            {
                // A tail call into a hook would be fine, but keep the hook's frame simple to reason about.
                tail.OpCode = OpCodes.Nop;
            }

            // The original instruction becomes the ldstr, so jumps and try boundaries that pointed
            // at the call now point at the start of the new code.
            var site = sites.At(instruction);
            instruction.OpCode = OpCodes.Ldstr;
            instruction.Operand = site;
            il.InsertAfter(instruction, il.Create(OpCodes.Call, module.ImportReference(hook)));
            Calls++;
        }
    }

    /// <summary>
    /// <c>[MethodImpl(Synchronized)]</c> makes the runtime take the monitor before the body starts,
    /// with no point to stop the thread first. So the flag is cleared and the body is wrapped the
    /// way <c>lock</c> compiles, calling the monitor hooks directly:
    /// <code>
    /// object l = this (or typeof(T)); bool taken = false;
    /// try { Hooks.MonitorEnter(l, ref taken, site); body } finally { if (taken) Hooks.MonitorExit(l, site); }
    /// </code>
    /// Every <c>ret</c> in the body becomes a <c>leave</c> to a single return at the end.
    /// </summary>
    private void WrapInLock(MethodDefinition method, Sites sites)
    {
        method.ImplAttributes &= ~MethodImplAttributes.Synchronized;

        var body = method.Body;
        var il = body.GetILProcessor();
        var lockObject = new VariableDefinition(module.TypeSystem.Object);
        var taken = new VariableDefinition(module.TypeSystem.Boolean);
        body.Variables.Add(lockObject);
        body.Variables.Add(taken);
        body.InitLocals = true;

        VariableDefinition? result = null;
        if (method.ReturnType.MetadataType != MetadataType.Void)
        {
            result = new VariableDefinition(method.ReturnType);
            body.Variables.Add(result);
        }

        var original = body.Instructions.ToList();

        // The single exit: load the result (if any) and return.
        var exit = result is null ? il.Create(OpCodes.Ret) : il.Create(OpCodes.Ldloc, result);
        foreach (var ret in original.Where(i => i.OpCode.Code == Code.Ret))
        {
            if (result is null)
            {
                ret.OpCode = OpCodes.Leave;
                ret.Operand = exit;
            }
            else
            {
                ret.OpCode = OpCodes.Stloc;
                ret.Operand = result;
                il.InsertAfter(ret, il.Create(OpCodes.Leave, exit));
            }
        }

        // Prologue: pick the lock object, then enter inside the try.
        var first = original[0];
        var prologue = new List<Instruction>();
        if (method.IsStatic)
        {
            prologue.Add(il.Create(OpCodes.Ldtoken, SelfType(method.DeclaringType)));
            prologue.Add(il.Create(OpCodes.Call, module.ImportReference(hooks.Get("TypeFromHandle", "System.RuntimeTypeHandle"))));
        }
        else
        {
            prologue.Add(il.Create(OpCodes.Ldarg_0));
        }

        prologue.Add(il.Create(OpCodes.Stloc, lockObject));
        prologue.Add(il.Create(OpCodes.Ldc_I4_0));
        prologue.Add(il.Create(OpCodes.Stloc, taken));
        var tryStart = il.Create(OpCodes.Ldloc, lockObject);
        prologue.Add(tryStart);
        prologue.Add(il.Create(OpCodes.Ldloca, taken));
        prologue.Add(il.Create(OpCodes.Ldstr, sites.First));
        prologue.Add(il.Create(OpCodes.Call, module.ImportReference(hooks.Get("MonitorEnter", "System.Object", "System.Boolean&", "System.String"))));
        foreach (var instruction in prologue)
        {
            il.InsertBefore(first, instruction);
        }

        // finally { if (taken) Hooks.MonitorExit(lockObject, site); }
        var endFinally = il.Create(OpCodes.Endfinally);
        var handlerStart = il.Create(OpCodes.Ldloc, taken);
        il.Append(handlerStart);
        il.Append(il.Create(OpCodes.Brfalse, endFinally));
        il.Append(il.Create(OpCodes.Ldloc, lockObject));
        il.Append(il.Create(OpCodes.Ldstr, sites.Last));
        il.Append(il.Create(OpCodes.Call, module.ImportReference(hooks.Get("MonitorExit", "System.Object", "System.String"))));
        il.Append(endFinally);
        il.Append(exit);
        if (result is not null)
        {
            il.Append(il.Create(OpCodes.Ret));
        }

        // The new handler encloses all existing ones, so it goes last in the table.
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = tryStart,
            TryEnd = handlerStart,
            HandlerStart = handlerStart,
            HandlerEnd = exit,
        });
    }

    /// <summary>The type itself as seen from inside it: <c>Foo&lt;T&gt;</c> rather than the open <c>Foo`1</c>.</summary>
    private static TypeReference SelfType(TypeDefinition type)
    {
        if (!type.HasGenericParameters)
        {
            return type;
        }

        var self = new GenericInstanceType(type);
        foreach (var parameter in type.GenericParameters)
        {
            self.GenericArguments.Add(parameter);
        }

        return self;
    }
}
