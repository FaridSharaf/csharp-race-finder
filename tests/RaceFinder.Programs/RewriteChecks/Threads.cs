namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Plain thread code; the rewriter turns it into hook calls.</summary>
internal static class Threads
{
    public static Thread Start(Action body)
    {
        var thread = new Thread(() => body());
        thread.Start();
        return thread;
    }

    public static void Join(params Thread[] threads)
    {
        foreach (var thread in threads)
        {
            thread.Join();
        }
    }
}
