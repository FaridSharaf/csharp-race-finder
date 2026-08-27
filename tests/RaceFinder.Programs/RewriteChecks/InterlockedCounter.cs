namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Interlocked updates never lose one, whatever the order.</summary>
public sealed class InterlockedCounter : IConcurrentProgram
{
    private static long s_total;
    private int _count;
    private int _claimed;

    public void Run()
    {
        Interlocked.Exchange(ref s_total, 0);
        var a = Threads.Start(Work);
        var b = Threads.Start(Work);
        Threads.Join(a, b);
        Check.That(_count == 2, $"count is {_count}, expected 2");
        Check.That(Interlocked.Read(ref s_total) == 4, "total should be 4");
        Check.That(_claimed == 1, "exactly one thread claims");

        var local = 0;
        Interlocked.Increment(ref local);
        Check.That(local == 1, "a local can be incremented too");
    }

    private void Work()
    {
        Interlocked.Increment(ref _count);
        Interlocked.Add(ref s_total, 2);
        Interlocked.CompareExchange(ref _claimed, 1, 0);
    }
}
