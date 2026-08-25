namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Read in one lock and write in another: an update can be lost between them.</summary>
public sealed class SplitLockCounter : IConcurrentProgram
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
        int value;
        lock (_lock)
        {
            value = _count;
        }

        lock (_lock)
        {
            _count = value + 1;
        }
    }
}
