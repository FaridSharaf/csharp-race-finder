using System.Diagnostics;
using System.Reflection;

namespace RaceFinder.Runtime;

/// <summary>
/// Site strings, <c>Namespace.Type.Method:line</c>. Nested types use <c>+</c>, as reflection does.
/// </summary>
public static class Sites
{
    /// <summary>
    /// The site where an exception was thrown: the top frame of its stack trace that is in program
    /// code, skipping the race finder itself and the framework. Null if there is no such frame.
    /// </summary>
    public static string? Of(Exception e)
    {
        foreach (var frame in new StackTrace(e, fNeedFileInfo: true).GetFrames())
        {
            if (frame.GetMethod() is not { } method || IsSkipped(method.Module.Assembly))
            {
                continue;
            }

            return Format(method, frame.GetFileLineNumber());
        }

        return null;
    }

    /// <summary>
    /// The site of the innermost program frame on the calling thread's stack, or "" if there is none:
    /// for code the framework calls back, such as a task scheduler, the program code that led to it.
    /// </summary>
    public static string OfCaller()
    {
        foreach (var frame in new StackTrace(1, fNeedFileInfo: true).GetFrames())
        {
            if (frame.GetMethod() is { } method && !IsSkipped(method.Module.Assembly))
            {
                return Format(method, frame.GetFileLineNumber());
            }
        }

        return "";
    }

    public static string Format(MethodBase method, int line)
    {
        var type = method.DeclaringType;
        if (type is { IsGenericType: true, IsGenericTypeDefinition: false })
        {
            type = type.GetGenericTypeDefinition();
        }

        var name = type is null ? method.Name : $"{type.FullName}.{method.Name}";
        return $"{name}:{line}";
    }

    private static bool IsSkipped(Assembly assembly)
    {
        if (assembly == typeof(Sites).Assembly)
        {
            return true;
        }

        var name = assembly.GetName().Name ?? "";
        return name is "mscorlib" or "netstandard" || name.StartsWith("System", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.", StringComparison.Ordinal);
    }
}
