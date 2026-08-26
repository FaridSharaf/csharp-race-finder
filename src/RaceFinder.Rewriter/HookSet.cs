using Mono.Cecil;

namespace RaceFinder.Rewriter;

/// <summary>
/// The hook methods in RaceFinder.dll, and which framework call each one replaces. A hook
/// replaces a call when it is named after it and takes the same parameters plus a trailing site
/// string: <c>Monitor.Enter(object, ref bool)</c> becomes <c>Hooks.MonitorEnter(object, ref bool, string)</c>.
/// For an instance method the hook also takes the instance first, and a constructor is replaced by a
/// hook that returns the new object: <c>new Thread(start)</c> becomes <c>Hooks.NewThread(start, string)</c>.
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
            if (instance)
            {
                if (parameters.Count == 0 || parameters[0] != declaringType)
                {
                    continue;
                }

                parameters.RemoveAt(0);
            }

            _replacements.Add(Key(declaringType, hook.Name[prefix.Length..], parameters, hook.ReturnType.FullName), hook);
        }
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
