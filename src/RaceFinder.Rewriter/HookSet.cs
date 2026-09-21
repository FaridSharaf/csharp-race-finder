using Mono.Cecil;

namespace RaceFinder.Rewriter;

/// <summary>
/// The hook methods in RaceFinder.dll, and which framework call each one replaces. A hook
/// replaces a call when it is named after it and takes the same parameters plus a trailing site
/// string: <c>Monitor.Enter(object, ref bool)</c> becomes <c>Hooks.MonitorEnter(object, ref bool, string)</c>.
/// For an instance method the hook also takes the instance first, and a constructor is replaced by a
/// hook that returns the new object: <c>new Thread(start)</c> becomes <c>Hooks.NewThread(start, string)</c>.
/// An instance method of a struct takes the instance by <c>ref</c>, the way IL passes it. Members whose
/// hook has another name, such as the clock properties, are mapped one by one.
/// </summary>
public sealed class HookSet
{
    public const string HooksType = "RaceFinder.Runtime.Hooks";
    public const string RewrittenAttribute = "RaceFinder.RaceFinderRewrittenAttribute";

    private readonly Dictionary<string, MethodDefinition> _replacements = new(StringComparer.Ordinal);
    private readonly TypeDefinition _hooks;

    private HookSet(ModuleDefinition raceFinder)
    {
        RaceFinder = raceFinder;
        _hooks = raceFinder.GetType(HooksType) ?? throw new InvalidOperationException($"{raceFinder.FileName} has no {HooksType}");
        Rewritten = raceFinder.GetType(RewrittenAttribute) ?? throw new InvalidOperationException($"{raceFinder.FileName} has no {RewrittenAttribute}");

        Replace("System.Threading.Monitor", "Monitor", instance: false);
        Replace("System.Threading.Thread", "Thread", instance: true);
        ReplaceConstructor("System.Threading.Thread", "NewThread");
        Map("System.Threading.Thread", "Sleep", "ThreadSleep", instance: false);
        Map("System.Threading.Thread", "Yield", "ThreadYield", instance: false);

        Replace("System.Threading.Lock", "Lock", instance: true);
        Replace("System.Threading.Lock/Scope", "LockScope", instance: true);
        Replace("System.Threading.SemaphoreSlim", "Semaphore", instance: true);
        Replace("System.Threading.ReaderWriterLockSlim", "RwLock", instance: true);
        Replace("System.Threading.ManualResetEventSlim", "Event", instance: true);
        ReplaceConstructor("System.Threading.Timer", "NewTimer");
        Replace("System.Threading.Timer", "Timer", instance: true);
        Map("System.IDisposable", "Dispose", "DisposableDispose", instance: true);

        Map("System.DateTime", "get_UtcNow", "ClockUtcNow", instance: false);
        Map("System.DateTime", "get_Now", "ClockNow", instance: false);
        Map("System.DateTimeOffset", "get_UtcNow", "ClockOffsetUtcNow", instance: false);
        Map("System.DateTimeOffset", "get_Now", "ClockOffsetNow", instance: false);
        Map("System.Environment", "get_TickCount", "ClockTickCount", instance: false);
        Map("System.Environment", "get_TickCount64", "ClockTickCount64", instance: false);
        Map("System.Diagnostics.Stopwatch", "GetTimestamp", "ClockTimestamp", instance: false);
        Map("System.Diagnostics.Stopwatch", "GetElapsedTime", "ClockElapsedTime", instance: false);
        Map("System.Diagnostics.Stopwatch", "StartNew", "StopwatchStartNew", instance: false);
        Replace("System.Diagnostics.Stopwatch", "Stopwatch", instance: true);
        Map("System.Diagnostics.Stopwatch", "get_Elapsed", "StopwatchElapsed", instance: true);
        Map("System.Diagnostics.Stopwatch", "get_ElapsedMilliseconds", "StopwatchElapsedMilliseconds", instance: true);
        Map("System.Diagnostics.Stopwatch", "get_ElapsedTicks", "StopwatchElapsedTicks", instance: true);
        Map("System.Diagnostics.Stopwatch", "get_IsRunning", "StopwatchIsRunning", instance: true);
    }

    /// <summary>
    /// Calls the race finder can't control yet. The rewriter puts <c>Hooks.Unsupported</c> in front of
    /// each, so a run stops with a tool error that names the call instead of blocking where nobody can
    /// see it. An empty member list means every member of the type.
    /// </summary>
    private static readonly (string Type, string[] Members, bool OnlyWithCancellationToken)[] UnsupportedMembers =
    [
        ("System.Threading.SemaphoreSlim", ["WaitAsync", "get_AvailableWaitHandle"], false),
        ("System.Threading.SemaphoreSlim", ["Wait"], true),
        ("System.Threading.ManualResetEventSlim", ["get_WaitHandle"], false),
        ("System.Threading.ManualResetEventSlim", ["Wait"], true),
        ("System.Threading.WaitHandle", ["WaitOne", "WaitAll", "WaitAny", "SignalAndWait"], false),
        ("System.Threading.Barrier", ["SignalAndWait"], false),
        ("System.Threading.CountdownEvent", ["Wait"], false),
        ("System.Threading.SpinLock", ["Enter", "TryEnter"], false),
        ("System.Threading.Thread", ["Interrupt"], false),
        ("System.Threading.ThreadPool", ["QueueUserWorkItem", "UnsafeQueueUserWorkItem", "RegisterWaitForSingleObject", "UnsafeRegisterWaitForSingleObject"], false),
        ("System.Threading.Tasks.Task", ["Run", "Start", "RunSynchronously", "Wait", "WaitAll", "WaitAny", "Delay"], false),
        ("System.Threading.Tasks.Task`1", ["Start", "RunSynchronously", "Wait", "get_Result"], false),
        ("System.Threading.Tasks.TaskFactory", ["StartNew"], false),
        ("System.Threading.Tasks.TaskFactory`1", ["StartNew"], false),
        ("System.Threading.Tasks.Parallel", [], false),
        ("System.Runtime.CompilerServices.TaskAwaiter", ["GetResult"], false),
        ("System.Runtime.CompilerServices.TaskAwaiter`1", ["GetResult"], false),
        ("System.Timers.Timer", ["Start", "set_Enabled"], false),

        // Dispose() has a hook; what is left here is Dispose(WaitHandle).
        ("System.Threading.Timer", ["Dispose", "DisposeAsync"], false),
    ];

    /// <summary>The name to report, such as <c>SemaphoreSlim.WaitAsync</c>, if the call isn't supported yet.</summary>
    public static string? Unsupported(MethodReference target)
    {
        var type = target.DeclaringType.GetElementType().FullName;
        foreach (var (unsupportedType, members, onlyWithToken) in UnsupportedMembers)
        {
            if (type == unsupportedType
                && (members.Length == 0 || members.Contains(target.Name))
                && (!onlyWithToken || target.Parameters.Any(p => p.ParameterType.FullName == "System.Threading.CancellationToken")))
            {
                var shortType = target.DeclaringType.GetElementType().Name;
                var tick = shortType.IndexOf('`', StringComparison.Ordinal);
                var name = target.Name.StartsWith("get_", StringComparison.Ordinal) || target.Name.StartsWith("set_", StringComparison.Ordinal)
                    ? target.Name[4..]
                    : target.Name;
                return $"{(tick < 0 ? shortType : shortType[..tick])}.{name}";
            }
        }

        return null;
    }

    public ModuleDefinition RaceFinder { get; }

    public TypeDefinition Rewritten { get; }

    public static HookSet Load(string raceFinderPath) => new(ModuleDefinition.ReadModule(raceFinderPath));

    /// <summary>The hook that replaces a call to <paramref name="target"/>, if there is one.</summary>
    public MethodDefinition? For(MethodReference target) =>
        _replacements.GetValueOrDefault(Key(target.DeclaringType.FullName, target.Name, target.Parameters.Select(p => p.ParameterType.FullName), target.ReturnType.FullName));

    /// <summary>A hook by name and parameter types, for code the rewriter emits itself.</summary>
    public MethodDefinition Get(string name, params string[] parameterTypes) =>
        _hooks.Methods.SingleOrDefault(m => m.Name == name && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameterTypes))
        ?? throw new InvalidOperationException($"{HooksType}.{name}({string.Join(", ", parameterTypes)}) is missing");

    private void Replace(string declaringType, string prefix, bool instance)
    {
        foreach (var hook in _hooks.Methods.Where(m => m.IsPublic && m.IsStatic && m.Name.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var parameters = hook.Parameters.Select(p => p.ParameterType.FullName).ToList();
            if (parameters.Count == 0 || parameters[^1] != "System.String")
            {
                continue;
            }

            parameters.RemoveAt(parameters.Count - 1);
            if (instance && !TakeInstance(parameters, declaringType))
            {
                continue;
            }

            _replacements.Add(Key(declaringType, hook.Name[prefix.Length..], parameters, hook.ReturnType.FullName), hook);
        }
    }

    /// <summary>Maps one member to a hook with another name: <c>DateTime.UtcNow</c> to <c>Hooks.ClockUtcNow</c>.</summary>
    private void Map(string declaringType, string member, string hookName, bool instance)
    {
        var mapped = false;
        foreach (var hook in _hooks.Methods.Where(m => m.IsPublic && m.IsStatic && m.Name == hookName))
        {
            var parameters = hook.Parameters.Select(p => p.ParameterType.FullName).ToList();
            if (parameters.Count == 0 || parameters[^1] != "System.String")
            {
                continue;
            }

            parameters.RemoveAt(parameters.Count - 1);
            if (instance && !TakeInstance(parameters, declaringType))
            {
                continue;
            }

            _replacements.Add(Key(declaringType, member, parameters, hook.ReturnType.FullName), hook);
            mapped = true;
        }

        if (!mapped)
        {
            throw new InvalidOperationException($"{HooksType}.{hookName} is missing");
        }
    }

    /// <summary>Removes the instance parameter: the type itself, or a <c>ref</c> to it for a struct.</summary>
    private static bool TakeInstance(List<string> parameters, string declaringType)
    {
        if (parameters.Count == 0 || (parameters[0] != declaringType && parameters[0] != declaringType + "&"))
        {
            return false;
        }

        parameters.RemoveAt(0);
        return true;
    }

    /// <summary><c>newobj T::.ctor(args)</c> becomes <c>call T hook(args, string)</c>, which leaves the same value on the stack.</summary>
    private void ReplaceConstructor(string type, string hookName)
    {
        foreach (var hook in _hooks.Methods.Where(m => m.IsPublic && m.IsStatic && m.Name == hookName && m.ReturnType.FullName == type))
        {
            var parameters = hook.Parameters.Select(p => p.ParameterType.FullName).ToList();
            if (parameters.Count > 0 && parameters[^1] == "System.String")
            {
                parameters.RemoveAt(parameters.Count - 1);
                _replacements.Add(Key(type, ".ctor", parameters, "System.Void"), hook);
            }
        }
    }

    private static string Key(string type, string name, IEnumerable<string> parameters, string returns) =>
        $"{returns} {type}::{name}({string.Join(",", parameters)})";
}
