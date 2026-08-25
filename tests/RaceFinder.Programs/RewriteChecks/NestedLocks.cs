namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Two threads take two locks, in the same or in opposite order.</summary>
public sealed class NestedLocks(bool sameOrder) : IConcurrentProgram
{
    private readonly object _a = new();
    private readonly object _b = new();

    public void Run()
    {
        var left = Threads.Start(() => Both(_a, _b));
        var right = Threads.Start(() => Both(sameOrder ? _a : _b, sameOrder ? _b : _a));
        Threads.Join(left, right);
    }

    private static void Both(object first, object second)
    {
        lock (first)
        {
            lock (second)
            {
            }
        }
    }
}
