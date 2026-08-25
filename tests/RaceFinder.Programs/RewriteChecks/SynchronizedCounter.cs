using System.Runtime.CompilerServices;

namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// Read and write in a synchronized method, with another lock in between as a scheduling point.
/// Correct only if the method really holds the monitor on <c>this</c> (or on the type, when static).
/// </summary>
public sealed class SynchronizedCounter(bool useStatic) : IConcurrentProgram
{
    private static int s_count;
    private readonly object _other = new();
    private int _count;

    public void Run()
    {
        s_count = 0;
        var a = Threads.Start(Increment);
        var b = Threads.Start(Increment);
        Threads.Join(a, b);
        var count = useStatic ? s_count : _count;
        Check.That(count == 2, $"count is {count}, expected 2");
        Check.That(!Monitor.IsEntered(this) && !Monitor.IsEntered(typeof(SynchronizedCounter)), "a synchronized method kept its lock");
    }

    private void Increment()
    {
        if (useStatic)
        {
            IncrementStatic(_other);
        }
        else
        {
            IncrementInstance();
        }
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    private int IncrementInstance()
    {
        var value = _count;
        lock (_other)
        {
        }

        _count = value + 1;
        return _count;
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    private static void IncrementStatic(object other)
    {
        var value = s_count;
        lock (other)
        {
        }

        if (value < 0)
        {
            return;
        }

        s_count = value + 1;
    }
}
