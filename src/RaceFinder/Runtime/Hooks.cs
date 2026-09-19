namespace RaceFinder.Runtime;

/// <summary>
/// What rewritten code calls in place of the thread operations it used to do. Each hook takes the
/// original arguments plus a site string, such as <c>LostUpdate.Increment:17</c>. Outside a run every
/// hook just does the original operation, so rewritten code still works on its own.
/// </summary>
public static partial class Hooks
{
    [ThreadStatic]
    private static int t_staticConstructorDepth;

    /// <summary>
    /// True while the thread runs a static constructor. Type initialization holds a runtime lock, so
    /// a thread must never pause inside one: every hook passes straight through there.
    /// </summary>
    internal static bool InStaticConstructor => t_staticConstructorDepth > 0;

    /// <summary>Called at the start of every rewritten static constructor.</summary>
    public static void CctorEnter() => t_staticConstructorDepth++;

    /// <summary>Called on the way out of every rewritten static constructor, also when it throws.</summary>
    public static void CctorExit() => t_staticConstructorDepth--;

    /// <summary>
    /// <c>Type.GetTypeFromHandle</c>, for the lock a rewritten static synchronized method takes.
    /// It lives here so rewritten code only needs references to RaceFinder, not to the framework.
    /// </summary>
    public static Type TypeFromHandle(RuntimeTypeHandle handle) => Type.GetTypeFromHandle(handle)!;

    /// <summary>
    /// Put in front of a call the race finder can't control yet, such as <c>SemaphoreSlim.WaitAsync</c>
    /// or <c>WaitHandle.WaitOne</c>; the call itself stays. In a run it is a tool error naming the call,
    /// and the thread unwinds at once rather than blocking where the scheduler can't see it.
    /// Outside a run it does nothing.
    /// </summary>
    public static void Unsupported(string member, string site)
    {
        if (Scheduler.Current is { Run: { } run } me)
        {
            run.ToolFailure($"{me} calls {member} at {site}, which the race finder doesn't support yet");
            throw new RunAbortedException();
        }
    }

    private static int Milliseconds(TimeSpan timeout, string name)
    {
        var ms = (long)timeout.TotalMilliseconds;
        return ms is >= Timeout.Infinite and <= int.MaxValue
            ? (int)ms
            : throw new ArgumentOutOfRangeException(name, timeout, "The timeout must be -1 ms (infinite) or between 0 and Int32.MaxValue ms.");
    }

    private static void CheckTimeout(int millisecondsTimeout, string name)
    {
        if (millisecondsTimeout < Timeout.Infinite)
        {
            throw new ArgumentOutOfRangeException(name, millisecondsTimeout, "The timeout must be -1 (infinite) or non-negative.");
        }
    }
}
