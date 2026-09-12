namespace RaceFinder.Runtime;

public static partial class Hooks
{
    private const string UnsynchronizedMessage = "Object synchronization method was called from an unsynchronized block of code.";

    /// <summary>Replaces <c>Monitor.Enter(obj)</c>. A scheduling point, enabled when the model says the monitor is free.</summary>
    public static void MonitorEnter(object obj, string site)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Enter(obj, site);

        // In a run the model has just said the monitor is free, so this never blocks.
        Monitor.Enter(obj);
    }

    /// <summary>Replaces <c>Monitor.Enter(obj, ref lockTaken)</c>, which is what <c>lock</c> compiles to.</summary>
    public static void MonitorEnter(object obj, ref bool lockTaken, string site)
    {
        if (lockTaken)
        {
            throw new ArgumentException("Argument must be initialized to false", nameof(lockTaken));
        }

        ArgumentNullException.ThrowIfNull(obj);
        Enter(obj, site);
        Monitor.Enter(obj, ref lockTaken);
    }

    /// <summary>
    /// Replaces every <c>Monitor.TryEnter</c> overload. Without a timeout it is always enabled, and
    /// returns false if another thread owns the monitor. With one, it waits on the virtual clock: it gets
    /// the monitor once it is free, or gives up when its deadline is the earliest.
    /// </summary>
    public static bool MonitorTryEnter(object obj, string site) => TryEnter(obj, 0, site);

    public static void MonitorTryEnter(object obj, ref bool lockTaken, string site) => TryEnter(obj, 0, ref lockTaken, site);

    public static bool MonitorTryEnter(object obj, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return TryEnter(obj, millisecondsTimeout, site);
    }

    public static void MonitorTryEnter(object obj, int millisecondsTimeout, ref bool lockTaken, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        TryEnter(obj, millisecondsTimeout, ref lockTaken, site);
    }

    public static bool MonitorTryEnter(object obj, TimeSpan timeout, string site) =>
        TryEnter(obj, Milliseconds(timeout, nameof(timeout)), site);

    public static void MonitorTryEnter(object obj, TimeSpan timeout, ref bool lockTaken, string site) =>
        TryEnter(obj, Milliseconds(timeout, nameof(timeout)), ref lockTaken, site);

    /// <summary>Replaces <c>Monitor.Exit(obj)</c>: the real exit, then the model lets go.</summary>
    public static void MonitorExit(object obj, string site)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            Monitor.Exit(obj);
            return;
        }

        if (run.IsAborting && !Monitor.IsEntered(obj))
        {
            // An aborted wait does not take the monitor back, so the lock's finally has nothing to exit.
            return;
        }

        Monitor.Exit(obj);
        run.Exited(me, obj, site);
    }

    /// <summary>Replaces <c>Monitor.Wait(obj)</c>. The wake-up is a scheduling point, enabled once pulsed.</summary>
    public static bool MonitorWait(object obj, string site) => Wait(obj, Timeout.Infinite, site);

    /// <summary>
    /// A timed wait may also wake when its deadline on the virtual clock is the earliest and the monitor
    /// is free, and then returns false.
    /// </summary>
    public static bool MonitorWait(object obj, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return Wait(obj, millisecondsTimeout, site);
    }

    public static bool MonitorWait(object obj, TimeSpan timeout, string site) =>
        Wait(obj, Milliseconds(timeout, nameof(timeout)), site);

    public static bool MonitorWait(object obj, int millisecondsTimeout, bool exitContext, string site) =>
        MonitorWait(obj, millisecondsTimeout, site);

    public static bool MonitorWait(object obj, TimeSpan timeout, bool exitContext, string site) =>
        MonitorWait(obj, timeout, site);

    /// <summary>Replaces <c>Monitor.Pulse(obj)</c>. Not a scheduling point; which waiter it wakes is a logged decision.</summary>
    public static void MonitorPulse(object obj, string site) => Pulse(obj, all: false, site);

    public static void MonitorPulseAll(object obj, string site) => Pulse(obj, all: true, site);

    /// <summary>In a run, waits until the scheduler lets this thread take the monitor.</summary>
    private static void Enter(object obj, string site)
    {
        if (Scheduler.Current is { Run: { } run } me)
        {
            run.Schedule(me, m => Operation.Enter(m.MonitorOf(obj), site));
        }
    }

    private static bool TryEnter(object obj, int millisecondsTimeout, string site)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return Monitor.TryEnter(obj, millisecondsTimeout);
        }

        if (!run.Schedule(me, m => Operation.TryEnter(m.MonitorOf(obj), site, millisecondsTimeout)).Result)
        {
            return false;
        }

        Monitor.Enter(obj);
        return true;
    }

    private static void TryEnter(object obj, int millisecondsTimeout, ref bool lockTaken, string site)
    {
        if (lockTaken)
        {
            throw new ArgumentException("Argument must be initialized to false", nameof(lockTaken));
        }

        ArgumentNullException.ThrowIfNull(obj);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            Monitor.TryEnter(obj, millisecondsTimeout, ref lockTaken);
            return;
        }

        if (run.Schedule(me, m => Operation.TryEnter(m.MonitorOf(obj), site, millisecondsTimeout)).Result)
        {
            Monitor.Enter(obj, ref lockTaken);
        }
    }

    private static bool Wait(object obj, int millisecondsTimeout, string site)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return Monitor.Wait(obj, millisecondsTimeout);
        }

        if (!Monitor.IsEntered(obj))
        {
            throw new SynchronizationLockException(UnsynchronizedMessage);
        }

        return run.Wait(me, obj, millisecondsTimeout, site);
    }

    private static void Pulse(object obj, bool all, string site)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            if (all)
            {
                Monitor.PulseAll(obj);
            }
            else
            {
                Monitor.Pulse(obj);
            }

            return;
        }

        if (!Monitor.IsEntered(obj))
        {
            throw new SynchronizationLockException(UnsynchronizedMessage);
        }

        // The real Pulse isn't called: waits in a run are done by the scheduler, not by Monitor.Wait.
        run.Pulse(me, obj, all, site);
    }
}
