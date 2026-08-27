namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Starts a thread that was made in code the rewriter never saw, so it can't be managed.</summary>
public sealed class StartsForeignThread(Thread thread) : IConcurrentProgram
{
    public void Run()
    {
        thread.Start();
        thread.Join();
    }
}
