namespace RaceFinder.Runtime;

public static partial class Hooks
{
    /// <summary>Replaces <c>SemaphoreSlim.Wait()</c>. A scheduling point, enabled while the model has permits.</summary>
    public static void SemaphoreWait(SemaphoreSlim semaphore, string site) => WaitSemaphore(semaphore, Timeout.Infinite, site);

    /// <summary>A timed wait gives up when its deadline on the virtual clock is the earliest.</summary>
    public static bool SemaphoreWait(SemaphoreSlim semaphore, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return WaitSemaphore(semaphore, millisecondsTimeout, site);
    }

    public static bool SemaphoreWait(SemaphoreSlim semaphore, TimeSpan timeout, string site) =>
        WaitSemaphore(semaphore, Milliseconds(timeout, nameof(timeout)), site);

    /// <summary>Replaces <c>SemaphoreSlim.Release()</c>. Not a scheduling point.</summary>
    public static int SemaphoreRelease(SemaphoreSlim semaphore, string site) => ReleaseSemaphore(semaphore, 1, site);

    public static int SemaphoreRelease(SemaphoreSlim semaphore, int releaseCount, string site) =>
        ReleaseSemaphore(semaphore, releaseCount, site);

    private static bool WaitSemaphore(SemaphoreSlim semaphore, int millisecondsTimeout, string site)
    {
        ArgumentNullException.ThrowIfNull(semaphore);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return semaphore.Wait(millisecondsTimeout);
        }

        var step = run.Schedule(me, m => Operation.SemaphoreWait(m.SemaphoreOf(semaphore, semaphore.CurrentCount), millisecondsTimeout, site));
        if (!step.Result)
        {
            return false;
        }

        Expect(run, semaphore.Wait(0), $"the SemaphoreSlim waited on at {site} had no permits although the model counted some");
        run.Completed(me, step);
        return true;
    }

    private static int ReleaseSemaphore(SemaphoreSlim semaphore, int releaseCount, string site)
    {
        ArgumentNullException.ThrowIfNull(semaphore);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return semaphore.Release(releaseCount);
        }

        // The real call first: it throws for a bad count or a full semaphore, and then the model stays as it was.
        var previous = semaphore.Release(releaseCount);
        run.Note(me, m => m.SemaphoreRelease(me, semaphore, previous, releaseCount, site));
        return previous;
    }
}
