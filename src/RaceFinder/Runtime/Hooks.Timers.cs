namespace RaceFinder.Runtime;

public static partial class Hooks
{
    /// <summary>
    /// Replaces <c>new Timer(callback, state, dueTime, period)</c>. Making the timer is a scheduling point
    /// that starts the timer's own managed thread; that thread sleeps on the virtual clock until the timer
    /// is due, runs the callback, and repeats for a periodic timer. In a run the real timer returned never
    /// fires: it only stands for the timer in <c>Change</c> and <c>Dispose</c>.
    /// </summary>
    public static Timer NewTimer(TimerCallback callback, object? state, int dueTime, int period, string site)
    {
        CheckTimeout(dueTime, nameof(dueTime));
        CheckTimeout(period, nameof(period));
        return MakeTimer(callback, state, hasState: true, dueTime, period, site);
    }

    public static Timer NewTimer(TimerCallback callback, object? state, long dueTime, long period, string site) =>
        NewTimer(callback, state, TimerMilliseconds(dueTime, nameof(dueTime)), TimerMilliseconds(period, nameof(period)), site);

    public static Timer NewTimer(TimerCallback callback, object? state, uint dueTime, uint period, string site) =>
        NewTimer(callback, state, TimerMilliseconds(dueTime == uint.MaxValue ? -1 : dueTime, nameof(dueTime)), TimerMilliseconds(period == uint.MaxValue ? -1 : period, nameof(period)), site);

    public static Timer NewTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period, string site) =>
        NewTimer(callback, state, Milliseconds(dueTime, nameof(dueTime)), Milliseconds(period, nameof(period)), site);

    /// <summary><c>new Timer(callback)</c>: stopped, with the timer itself as the callback's state.</summary>
    public static Timer NewTimer(TimerCallback callback, string site) =>
        MakeTimer(callback, null, hasState: false, Timeout.Infinite, Timeout.Infinite, site);

    /// <summary>Replaces <c>timer.Change(dueTime, period)</c>. Not a scheduling point.</summary>
    public static bool TimerChange(Timer timer, int dueTime, int period, string site)
    {
        ArgumentNullException.ThrowIfNull(timer);
        CheckTimeout(dueTime, nameof(dueTime));
        CheckTimeout(period, nameof(period));
        if (ManagedTimer(timer) is not { } run)
        {
            return timer.Change(dueTime, period);
        }

        var me = Scheduler.Current!;
        run.Note(me, m => m.TimerChange(me, timer, dueTime, period, site));
        return true;
    }

    public static bool TimerChange(Timer timer, long dueTime, long period, string site) =>
        TimerChange(timer, TimerMilliseconds(dueTime, nameof(dueTime)), TimerMilliseconds(period, nameof(period)), site);

    public static bool TimerChange(Timer timer, uint dueTime, uint period, string site) =>
        TimerChange(timer, TimerMilliseconds(dueTime == uint.MaxValue ? -1 : dueTime, nameof(dueTime)), TimerMilliseconds(period == uint.MaxValue ? -1 : period, nameof(period)), site);

    public static bool TimerChange(Timer timer, TimeSpan dueTime, TimeSpan period, string site) =>
        TimerChange(timer, Milliseconds(dueTime, nameof(dueTime)), Milliseconds(period, nameof(period)), site);

    /// <summary>Replaces <c>timer.Dispose()</c>. Not a scheduling point; the timer's thread then ends.</summary>
    public static void TimerDispose(Timer timer, string site)
    {
        ArgumentNullException.ThrowIfNull(timer);
        timer.Dispose();
        if (ManagedTimer(timer) is { } run)
        {
            var me = Scheduler.Current!;
            run.Note(me, m => m.TimerStop(me, timer, site));
        }
    }

    /// <summary>
    /// Replaces <c>IDisposable.Dispose()</c>, which is what <c>using</c> on a timer compiles to. Anything
    /// but a timer is just disposed.
    /// </summary>
    public static void DisposableDispose(IDisposable disposable, string site)
    {
        if (disposable is Timer timer)
        {
            TimerDispose(timer, site);
            return;
        }

        disposable.Dispose();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Timer, Scheduler> TimerRuns = [];

    private static Timer MakeTimer(TimerCallback callback, object? state, bool hasState, int dueTime, int period, string site)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return hasState ? new Timer(callback, state, dueTime, period) : new Timer(callback);
        }

        var timer = new Timer(static _ => { }, null, Timeout.Infinite, Timeout.Infinite);
        var callbackState = hasState ? state : timer;
        TimerRuns.AddOrUpdate(timer, run);

        TimerState? model = null;
        var slot = new Slot();
        var thread = Scheduler.NewRealThread(slot, () =>
        {
            // The thread's first pause was already the wait for the first firing.
            var self = Scheduler.Current!;
            var fire = slot.FirstStep!.Result;
            while (fire)
            {
                callback(callbackState);
                fire = run.Schedule(self, _ => Operation.TimerWait(model!, site)).Result;
            }
        });

        var step = run.Schedule(me, m => Operation.TimerStart(model = m.TimerOf(timer, dueTime, period), site));
        slot.First = Operation.TimerWait(model!, site);
        run.StartChild(slot, step.Started!, thread, thread.Start);
        return timer;
    }

    /// <summary>The run a timer belongs to, if it was made in the current run and the caller is managed.</summary>
    private static Scheduler? ManagedTimer(Timer timer) =>
        Scheduler.Current is { Run: { } run } && TimerRuns.TryGetValue(timer, out var owner) && owner == run ? run : null;

    private static int TimerMilliseconds(long milliseconds, string name)
    {
        if (milliseconds is < -1 or > int.MaxValue - 1)
        {
            throw new ArgumentOutOfRangeException(name, milliseconds, "The number must be either -1 (infinite) or between 0 and 4294967294.");
        }

        return (int)milliseconds;
    }
}
