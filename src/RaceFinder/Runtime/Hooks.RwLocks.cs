namespace RaceFinder.Runtime;

public static partial class Hooks
{
    /// <summary>Replaces <c>ReaderWriterLockSlim.EnterReadLock()</c>. A scheduling point.</summary>
    public static void RwLockEnterReadLock(ReaderWriterLockSlim rwLock, string site) => EnterRw(rwLock, RwMode.Read, Timeout.Infinite, site);

    public static bool RwLockTryEnterReadLock(ReaderWriterLockSlim rwLock, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return EnterRw(rwLock, RwMode.Read, millisecondsTimeout, site);
    }

    public static bool RwLockTryEnterReadLock(ReaderWriterLockSlim rwLock, TimeSpan timeout, string site) =>
        EnterRw(rwLock, RwMode.Read, Milliseconds(timeout, nameof(timeout)), site);

    public static void RwLockExitReadLock(ReaderWriterLockSlim rwLock, string site) => ExitRw(rwLock, RwMode.Read, site);

    public static void RwLockEnterUpgradeableReadLock(ReaderWriterLockSlim rwLock, string site) =>
        EnterRw(rwLock, RwMode.Upgradeable, Timeout.Infinite, site);

    public static bool RwLockTryEnterUpgradeableReadLock(ReaderWriterLockSlim rwLock, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return EnterRw(rwLock, RwMode.Upgradeable, millisecondsTimeout, site);
    }

    public static bool RwLockTryEnterUpgradeableReadLock(ReaderWriterLockSlim rwLock, TimeSpan timeout, string site) =>
        EnterRw(rwLock, RwMode.Upgradeable, Milliseconds(timeout, nameof(timeout)), site);

    public static void RwLockExitUpgradeableReadLock(ReaderWriterLockSlim rwLock, string site) => ExitRw(rwLock, RwMode.Upgradeable, site);

    public static void RwLockEnterWriteLock(ReaderWriterLockSlim rwLock, string site) => EnterRw(rwLock, RwMode.Write, Timeout.Infinite, site);

    public static bool RwLockTryEnterWriteLock(ReaderWriterLockSlim rwLock, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return EnterRw(rwLock, RwMode.Write, millisecondsTimeout, site);
    }

    public static bool RwLockTryEnterWriteLock(ReaderWriterLockSlim rwLock, TimeSpan timeout, string site) =>
        EnterRw(rwLock, RwMode.Write, Milliseconds(timeout, nameof(timeout)), site);

    public static void RwLockExitWriteLock(ReaderWriterLockSlim rwLock, string site) => ExitRw(rwLock, RwMode.Write, site);

    private static bool EnterRw(ReaderWriterLockSlim rwLock, RwMode mode, int millisecondsTimeout, string site)
    {
        ArgumentNullException.ThrowIfNull(rwLock);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return RealTryEnter(rwLock, mode, millisecondsTimeout);
        }

        var step = run.Schedule(me, m => Operation.RwEnter(m.RwLockOf(rwLock), mode, millisecondsTimeout, site));
        if (!step.Result)
        {
            return false;
        }

        // Throws LockRecursionException where the lock's policy says so; then the model stays as it was.
        Expect(run, RealTryEnter(rwLock, mode, 0), $"the ReaderWriterLockSlim entered at {site} was busy although the model said it was free");
        run.Completed(me, step);
        return true;
    }

    private static void ExitRw(ReaderWriterLockSlim rwLock, RwMode mode, string site)
    {
        ArgumentNullException.ThrowIfNull(rwLock);
        var me = Scheduler.Current;
        if (me?.Run is { IsAborting: true } && !IsHeld(rwLock, mode))
        {
            return;
        }

        switch (mode)
        {
            case RwMode.Read:
                rwLock.ExitReadLock();
                break;
            case RwMode.Upgradeable:
                rwLock.ExitUpgradeableReadLock();
                break;
            default:
                rwLock.ExitWriteLock();
                break;
        }

        if (me is { Run: { } run })
        {
            run.Note(me, m => m.RwExit(me, rwLock, mode, site));
        }
    }

    private static bool RealTryEnter(ReaderWriterLockSlim rwLock, RwMode mode, int millisecondsTimeout) => mode switch
    {
        RwMode.Read => rwLock.TryEnterReadLock(millisecondsTimeout),
        RwMode.Upgradeable => rwLock.TryEnterUpgradeableReadLock(millisecondsTimeout),
        _ => rwLock.TryEnterWriteLock(millisecondsTimeout),
    };

    private static bool IsHeld(ReaderWriterLockSlim rwLock, RwMode mode) => mode switch
    {
        RwMode.Read => rwLock.IsReadLockHeld,
        RwMode.Upgradeable => rwLock.IsUpgradeableReadLockHeld,
        _ => rwLock.IsWriteLockHeld,
    };
}
