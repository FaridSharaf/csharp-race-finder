using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace RaceFinder.Rewriter;

/// <summary>
/// Rewrites one method body so every thread interaction goes through a hook:
/// <list type="bullet">
/// <item>static constructors are marked, so nothing inside them is scheduled;</item>
/// <item>synchronized methods get an explicit lock;</item>
/// <item>calls (and <c>new Thread</c>) that have a hook become calls to that hook, with the site appended;</item>
/// <item><c>Volatile.Read/Write</c> and <c>Interlocked</c> calls get a hook call in front of them;</item>
/// <item>accesses to <c>volatile</c> fields get a hook call in front of them.</item>
/// </list>
/// New code always takes over the original first instruction, so jumps and try boundaries that pointed
/// at it land at the start of the new code.
/// </summary>
public sealed class MethodRewriter(ModuleDefinition module, HookSet hooks)
{
    private const string VolatileType = "System.Threading.Volatile";
    private const string InterlockedType = "System.Threading.Interlocked";

    private MethodReference? _volatileRead;
    private MethodReference? _volatileWrite;
    private MethodReference? _atomic;
    private MethodReference? _unsupported;

    public int Calls { get; private set; }

    public int Fields { get; private set; }

    /// <summary>Calls the race finder can't control yet, each now led by <c>Hooks.Unsupported</c>.</summary>
    public int UnsupportedCalls { get; private set; }

    public int Synchronized { get; private set; }

    public int StaticConstructors { get; private set; }

    public List<string> Warnings { get; } = [];

    private MethodReference VolatileReadHook => _volatileRead ??= Import("VolatileRead", "System.Object", "System.String", "System.String");

    private MethodReference VolatileWriteHook => _volatileWrite ??= Import("VolatileWrite", "System.Object", "System.String", "System.String");

    private MethodReference AtomicHook => _atomic ??= Import("Atomic", "System.String", "System.String");

    private MethodReference UnsupportedHook => _unsupported ??= Import("Unsupported", "System.String", "System.String");

    public void Rewrite(MethodDefinition method)
    {
        if (!method.HasBody)
        {
            return;
        }

        var sites = new Sites(method);
        var original = method.Body.Instructions.ToList();
        var fieldNames = FindAtomicFields(original);
        method.Body.SimplifyMacros();

        if (method.IsConstructor && method.IsStatic)
        {
            WrapStaticConstructor(method);
            StaticConstructors++;
        }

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

        var il = method.Body.GetILProcessor();
        foreach (var instruction in original)
        {
            if (instruction.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj && instruction.Operand is MethodReference target)
            {
                RewriteCall(il, instruction, target, sites.At(instruction), fieldNames);
            }
            else if (instruction.OpCode.Code == Code.Volatile && instruction.Next?.Operand is FieldReference field)
            {
                RewriteVolatileField(method, il, instruction, field, sites.At(instruction));
            }
        }

        method.Body.OptimizeMacros();
    }

    // ---- Calls ----

    private void RewriteCall(ILProcessor il, Instruction instruction, MethodReference target, string site, Dictionary<Instruction, string> fieldNames)
    {
        // A constrained call passes a managed pointer, which a hook taking the interface can't accept.
        if (hooks.For(target) is { } hook && instruction.Previous is not { OpCode.Code: Code.Constrained })
        {
            if (instruction.Previous is { OpCode.Code: Code.Tail } tail)
            {
                tail.OpCode = OpCodes.Nop;
            }

            // ldstr site; call hook. The hook takes the same arguments plus the site.
            Replace(il, instruction, il.Create(OpCodes.Ldstr, site), il.Create(OpCodes.Call, module.ImportReference(hook)));
            Calls++;
            return;
        }

        if (HookSet.Unsupported(target) is { } member)
        {
            // ldstr member; ldstr site; call Unsupported; then the call as it was, prefix included.
            var anchor = instruction.Previous is { OpCode.OpCodeType: OpCodeType.Prefix } prefix ? prefix : instruction;
            var again = anchor == instruction ? il.Create(instruction.OpCode, target) : Clone(il, anchor);
            Replace(il, anchor, il.Create(OpCodes.Ldstr, member), il.Create(OpCodes.Ldstr, site), il.Create(OpCodes.Call, UnsupportedHook), again);
            UnsupportedCalls++;
            return;
        }

        if (!fieldNames.TryGetValue(instruction, out var fieldName))
        {
            return;
        }

        // A hook in front of the call that leaves the stack as it was; the real call stays.
        var call = il.Create(instruction.OpCode, target);
        if (target.DeclaringType.FullName == VolatileType)
        {
            var hookMethod = target.Name == "Read" ? VolatileReadHook : VolatileWriteHook;
            Replace(il, instruction, il.Create(OpCodes.Ldnull), il.Create(OpCodes.Ldstr, fieldName), il.Create(OpCodes.Ldstr, site), il.Create(OpCodes.Call, hookMethod), call);
        }
        else
        {
            Replace(il, instruction, il.Create(OpCodes.Ldstr, fieldName), il.Create(OpCodes.Ldstr, site), il.Create(OpCodes.Call, AtomicHook), call);
        }

        Calls++;
    }

    /// <summary>
    /// The field each <c>Volatile.Read/Write</c> or <c>Interlocked</c> call works on, read before the
    /// body changes. Calls whose first argument isn't a field address are named after the call instead.
    /// </summary>
    private static Dictionary<Instruction, string> FindAtomicFields(List<Instruction> instructions)
    {
        var names = new Dictionary<Instruction, string>();
        foreach (var instruction in instructions)
        {
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt) || instruction.Operand is not MethodReference target)
            {
                continue;
            }

            var type = target.DeclaringType.FullName;
            var isVolatile = type == VolatileType && target.Name is "Read" or "Write";
            var isInterlocked = type == InterlockedType;
            if (!(isVolatile || isInterlocked) || target.Parameters.Count == 0 || !target.Parameters[0].ParameterType.IsByReference)
            {
                continue;
            }

            names[instruction] = StackScan.FirstArgumentField(instruction, target) is { } field
                ? FieldName(field)
                : $"{type}.{target.Name}";
        }

        return names;
    }

    // ---- Volatile fields ----

    /// <summary>
    /// <c>volatile. ldfld/stfld/ldsfld/stsfld</c>: a hook call goes in front of the prefix, with the object
    /// that owns the field (null for a static field or a field of a struct). For <c>stfld</c> the value is
    /// put in a local first, so the object under it can be passed to the hook.
    /// </summary>
    private void RewriteVolatileField(MethodDefinition method, ILProcessor il, Instruction prefix, FieldReference field, string site)
    {
        var access = prefix.Next;
        var write = access.OpCode.Code is Code.Stfld or Code.Stsfld;
        var hook = write ? VolatileWriteHook : VolatileReadHook;
        var hasObject = access.OpCode.Code is Code.Ldfld or Code.Stfld && !field.DeclaringType.IsValueType;
        var name = il.Create(OpCodes.Ldstr, FieldName(field));
        var at = il.Create(OpCodes.Ldstr, site);
        var call = il.Create(OpCodes.Call, hook);
        var newPrefix = il.Create(OpCodes.Volatile);

        if (!hasObject)
        {
            Replace(il, prefix, il.Create(OpCodes.Ldnull), name, at, call, newPrefix);
        }
        else if (!write)
        {
            Replace(il, prefix, il.Create(OpCodes.Dup), name, at, call, newPrefix);
        }
        else
        {
            var value = new VariableDefinition(FieldType(field));
            method.Body.Variables.Add(value);
            Replace(il, prefix, il.Create(OpCodes.Stloc, value), il.Create(OpCodes.Dup), name, at, call, il.Create(OpCodes.Ldloc, value), newPrefix);
        }

        Fields++;
    }

    /// <summary>The field's type as seen at the access: <c>T</c> filled in, the volatile modifier dropped.</summary>
    private TypeReference FieldType(FieldReference field)
    {
        var type = field.FieldType;
        while (type is RequiredModifierType or OptionalModifierType)
        {
            type = ((TypeSpecification)type).ElementType;
        }

        if (type is GenericParameter { Type: GenericParameterType.Type } parameter && field.DeclaringType is GenericInstanceType instance)
        {
            type = instance.GenericArguments[parameter.Position];
        }

        return module.ImportReference(type);
    }

    private static string FieldName(FieldReference field) => $"{Sites.TypeName(field.DeclaringType.GetElementType())}.{field.Name}";

    // ---- Wrapping a whole body ----

    /// <summary>Static constructors run with every hook passing through: <c>CctorEnter(); try { body } finally { CctorExit(); }</c>.</summary>
    private void WrapStaticConstructor(MethodDefinition method)
    {
        var enter = Import("CctorEnter");
        var exit = Import("CctorExit");
        WrapInTryFinally(
            method,
            before: il => [il.Create(OpCodes.Call, enter)],
            tryPrologue: _ => [],
            inFinally: il => [il.Create(OpCodes.Call, exit)]);
    }

    /// <summary>
    /// <c>[MethodImpl(Synchronized)]</c> makes the runtime take the monitor before the body starts,
    /// with no point to stop the thread first. So the flag is cleared and the body is wrapped the way
    /// <c>lock</c> compiles, calling the monitor hooks directly:
    /// <code>
    /// object l = this (or typeof(T)); bool taken = false;
    /// try { Hooks.MonitorEnter(l, ref taken, site); body } finally { if (taken) Hooks.MonitorExit(l, site); }
    /// </code>
    /// </summary>
    private void WrapInLock(MethodDefinition method, Sites sites)
    {
        method.ImplAttributes &= ~MethodImplAttributes.Synchronized;
        var lockObject = new VariableDefinition(module.TypeSystem.Object);
        var taken = new VariableDefinition(module.TypeSystem.Boolean);
        method.Body.Variables.Add(lockObject);
        method.Body.Variables.Add(taken);
        var enter = Import("MonitorEnter", "System.Object", "System.Boolean&", "System.String");
        var exit = Import("MonitorExit", "System.Object", "System.String");
        var typeFromHandle = Import("TypeFromHandle", "System.RuntimeTypeHandle");

        WrapInTryFinally(
            method,
            before: il => method.IsStatic
                ? [il.Create(OpCodes.Ldtoken, SelfType(method.DeclaringType)), il.Create(OpCodes.Call, typeFromHandle), il.Create(OpCodes.Stloc, lockObject), il.Create(OpCodes.Ldc_I4_0), il.Create(OpCodes.Stloc, taken)]
                : [il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Stloc, lockObject), il.Create(OpCodes.Ldc_I4_0), il.Create(OpCodes.Stloc, taken)],
            tryPrologue: il => [il.Create(OpCodes.Ldloc, lockObject), il.Create(OpCodes.Ldloca, taken), il.Create(OpCodes.Ldstr, sites.First), il.Create(OpCodes.Call, enter)],
            inFinally: il =>
            {
                var skip = il.Create(OpCodes.Nop);
                return [il.Create(OpCodes.Ldloc, taken), il.Create(OpCodes.Brfalse, skip), il.Create(OpCodes.Ldloc, lockObject), il.Create(OpCodes.Ldstr, sites.Last), il.Create(OpCodes.Call, exit), skip];
            });
    }

    /// <summary>
    /// Wraps the whole body: <c>before; try { tryPrologue; body } finally { inFinally }</c>. Every
    /// <c>ret</c> in the body becomes a <c>leave</c> to a single return after the finally.
    /// </summary>
    private void WrapInTryFinally(
        MethodDefinition method,
        Func<ILProcessor, List<Instruction>> before,
        Func<ILProcessor, List<Instruction>> tryPrologue,
        Func<ILProcessor, List<Instruction>> inFinally)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        body.InitLocals = true;

        VariableDefinition? result = null;
        if (method.ReturnType.MetadataType != MetadataType.Void)
        {
            result = new VariableDefinition(method.ReturnType);
            body.Variables.Add(result);
        }

        var original = body.Instructions.ToList();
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

        // A jump to the first instruction stays inside the try, as it was inside the body.
        var first = original[0];
        var prologue = tryPrologue(il);
        var tryStart = prologue.FirstOrDefault() ?? first;
        foreach (var instruction in before(il).Concat(prologue))
        {
            il.InsertBefore(first, instruction);
        }

        var handler = inFinally(il);
        handler.Add(il.Create(OpCodes.Endfinally));
        foreach (var instruction in handler)
        {
            il.Append(instruction);
        }

        il.Append(exit);
        if (result is not null)
        {
            il.Append(il.Create(OpCodes.Ret));
        }

        // Nop markers inside the handler (jump targets) are fine as they are; the new handler encloses
        // all existing ones, so it goes last in the table.
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = tryStart,
            TryEnd = handler[0],
            HandlerStart = handler[0],
            HandlerEnd = exit,
        });
    }

    // ---- Helpers ----

    /// <summary>
    /// Turns <paramref name="original"/> into the first of <paramref name="code"/> and inserts the rest
    /// after it, so whatever pointed at the original instruction now points at the new code.
    /// </summary>
    /// <summary>A copy of a prefix instruction such as <c>constrained.</c> or <c>tail.</c>.</summary>
    private static Instruction Clone(ILProcessor il, Instruction prefix) => prefix.Operand switch
    {
        null => il.Create(prefix.OpCode),
        TypeReference type => il.Create(prefix.OpCode, type),
        _ => throw new InvalidOperationException($"can't copy the prefix {prefix}"),
    };

    private static void Replace(ILProcessor il, Instruction original, params Instruction[] code)
    {
        original.OpCode = code[0].OpCode;
        original.Operand = code[0].Operand;
        var last = original;
        foreach (var instruction in code.Skip(1))
        {
            il.InsertAfter(last, instruction);
            last = instruction;
        }
    }

    private MethodReference Import(string name, params string[] parameterTypes) => module.ImportReference(hooks.Get(name, parameterTypes));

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
