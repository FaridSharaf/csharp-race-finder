namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Single-thread checks that rewritten monitor code behaves exactly like the original.</summary>
public sealed class MonitorEdgeCases : IConcurrentProgram
{
    private readonly object _lock = new();

    public void Run()
    {
        // A lock body that throws still releases a reentrant lock.
        try
        {
            lock (_lock)
            {
                lock (_lock)
                {
                    throw new FormatException();
                }
            }
        }
        catch (FormatException)
        {
        }

        Check.That(!Monitor.IsEntered(_lock), "the lock was not released after the exception");

        // Explicit Enter and Exit, TryEnter overloads.
        Monitor.Enter(_lock);
        Check.That(Monitor.TryEnter(_lock), "TryEnter by the owner should succeed");
        Monitor.Exit(_lock);
        Monitor.Exit(_lock);

        var taken = false;
        Monitor.TryEnter(_lock, 10, ref taken);
        Check.That(taken, "TryEnter(10 ms) on a free lock should succeed");
        Monitor.Exit(_lock);
        Check.That(Monitor.TryEnter(_lock, TimeSpan.Zero), "TryEnter(0) on a free lock should succeed");
        Monitor.Exit(_lock);

        // A timed wait that nobody pulses times out, and comes back holding the lock.
        lock (_lock)
        {
            Check.That(!Monitor.Wait(_lock, 5), "nobody pulses, so the wait should time out");
            Check.That(Monitor.IsEntered(_lock), "Wait should come back holding the lock");
            Monitor.PulseAll(_lock);
        }

        // Wait, Pulse and Exit without the lock throw, as they always do.
        Expect<SynchronizationLockException>(() => Monitor.Wait(_lock));
        Expect<SynchronizationLockException>(() => Monitor.Pulse(_lock));
        Expect<SynchronizationLockException>(() => Monitor.Exit(_lock));
        Expect<ArgumentNullException>(() => Monitor.Enter(null!));
    }

    private static void Expect<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new CheckFailedException($"expected {typeof(T).Name}");
    }
}
