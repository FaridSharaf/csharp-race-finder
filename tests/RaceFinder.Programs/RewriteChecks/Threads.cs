using RaceFinder.Runtime;

namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// Starts and joins threads through the hooks by hand. Thread creation isn't rewritten yet, and
/// these programs only check what the rewriter does to locks and monitors.
/// </summary>
internal static class Threads
{
    public static Thread Start(Action body)
    {
        var thread = Hooks.NewThread(() => body(), "Threads.Start:1");
        Hooks.ThreadStart(thread, "Threads.Start:2");
        return thread;
    }

    public static void Join(params Thread[] threads)
    {
        foreach (var thread in threads)
        {
            Hooks.ThreadJoin(thread, "Threads.Join:1");
        }
    }
}
