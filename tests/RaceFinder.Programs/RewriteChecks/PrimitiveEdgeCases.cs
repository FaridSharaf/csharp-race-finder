namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Exceptions the real primitives throw, which must still come out of rewritten code.</summary>
public sealed class PrimitiveEdgeCases : IConcurrentProgram
{
    public void Run()
    {
        LockScopeReleasesOnException();
        RecursionStillThrows();
        OverReleaseStillThrows();
    }

    private static void LockScopeReleasesOnException()
    {
        var gate = new Lock();
        try
        {
            lock (gate)
            {
                throw new InvalidOperationException("inside");
            }
        }
        catch (InvalidOperationException)
        {
        }

        Check.That(!gate.IsHeldByCurrentThread, "the lock is still held after the block threw");
        var other = Threads.Start(() =>
        {
            lock (gate)
            {
            }
        });
        Threads.Join(other);
    }

    private static void RecursionStillThrows()
    {
        var rwLock = new ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion);
        rwLock.EnterReadLock();
        try
        {
            rwLock.EnterReadLock();
            Check.That(false, "a second read lock was taken under NoRecursion");
        }
        catch (LockRecursionException)
        {
        }

        rwLock.ExitReadLock();
        Check.That(!rwLock.IsReadLockHeld, "the read lock is still held");

        // The model must not count the failed entry: a writer can go in now.
        var writer = Threads.Start(() =>
        {
            rwLock.EnterWriteLock();
            rwLock.ExitWriteLock();
        });
        Threads.Join(writer);
    }

    private static void OverReleaseStillThrows()
    {
        var semaphore = new SemaphoreSlim(1, 1);
        try
        {
            semaphore.Release();
            Check.That(false, "a full semaphore took another permit");
        }
        catch (SemaphoreFullException)
        {
        }

        semaphore.Wait();
        Check.That(semaphore.CurrentCount == 0, $"{semaphore.CurrentCount} permits left");
        semaphore.Release();
    }
}

/// <summary>Waits on an AutoResetEvent, which Milestone 2 doesn't model.</summary>
public sealed class UsesAutoResetEvent : IConcurrentProgram
{
    public void Run()
    {
        using var signal = new AutoResetEvent(true);
        signal.WaitOne();
    }
}
