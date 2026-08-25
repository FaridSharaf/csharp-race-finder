namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Read and write in one lock: correct under every order.</summary>
public sealed class LockedCounter : IConcurrentProgram
{
    private readonly object _lock = new();
    private int _count;

    public void Run()
    {
        var a = Threads.Start(Increment);
        var b = Threads.Start(Increment);
        Threads.Join(a, b);
        Check.That(_count == 2, $"count is {_count}, expected 2");
    }

    private void Increment()
    {
        lock (_lock)
        {
            var value = _count;
            _count = value + 1;
        }
    }
}
