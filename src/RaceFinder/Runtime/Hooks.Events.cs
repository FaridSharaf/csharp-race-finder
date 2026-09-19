namespace RaceFinder.Runtime;

public static partial class Hooks
{
    /// <summary>Replaces <c>ManualResetEventSlim.Wait()</c>. A scheduling point, enabled while the event is set.</summary>
    public static void EventWait(ManualResetEventSlim manualResetEvent, string site) => WaitEvent(manualResetEvent, Timeout.Infinite, site);

    public static bool EventWait(ManualResetEventSlim manualResetEvent, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return WaitEvent(manualResetEvent, millisecondsTimeout, site);
    }

    public static bool EventWait(ManualResetEventSlim manualResetEvent, TimeSpan timeout, string site) =>
        WaitEvent(manualResetEvent, Milliseconds(timeout, nameof(timeout)), site);

    /// <summary>Replaces <c>ManualResetEventSlim.Set()</c>. Not a scheduling point.</summary>
    public static void EventSet(ManualResetEventSlim manualResetEvent, string site)
    {
        ArgumentNullException.ThrowIfNull(manualResetEvent);
        var wasSet = manualResetEvent.IsSet;
        manualResetEvent.Set();
        if (Scheduler.Current is { Run: { } run } me)
        {
            run.Note(me, m => m.EventSet(me, manualResetEvent, wasSet, site));
        }
    }

    /// <summary>Replaces <c>ManualResetEventSlim.Reset()</c>. Not a scheduling point.</summary>
    public static void EventReset(ManualResetEventSlim manualResetEvent, string site)
    {
        ArgumentNullException.ThrowIfNull(manualResetEvent);
        var wasSet = manualResetEvent.IsSet;
        manualResetEvent.Reset();
        if (Scheduler.Current is { Run: { } run } me)
        {
            run.Note(me, m => m.EventReset(me, manualResetEvent, wasSet, site));
        }
    }

    private static bool WaitEvent(ManualResetEventSlim manualResetEvent, int millisecondsTimeout, string site)
    {
        ArgumentNullException.ThrowIfNull(manualResetEvent);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return manualResetEvent.Wait(millisecondsTimeout);
        }

        var step = run.Schedule(me, m => Operation.EventWait(m.EventOf(manualResetEvent, manualResetEvent.IsSet), millisecondsTimeout, site));
        if (!step.Result)
        {
            return false;
        }

        Expect(run, manualResetEvent.IsSet, $"the ManualResetEventSlim waited on at {site} was not set although the model said it was");
        run.Completed(me, step);
        return true;
    }
}
