using System.Runtime.CompilerServices;

namespace RaceFinder.Runtime;

public static partial class Hooks
{
    // Every thread made through NewThread, so Start and Join can find its managed state.
    private static readonly ConditionalWeakTable<Thread, Slot> Slots = new();

    /// <summary>
    /// Replaces <c>new Thread(start)</c>. The same kind of thread is made, but its body is wrapped so the
    /// scheduler sees it begin and end, and an exception in it is reported instead of ending the process.
    /// Threads are made background threads, so a thread stuck in a broken run can't keep the process alive.
    /// </summary>
    public static Thread NewThread(ThreadStart start, string site)
    {
        ArgumentNullException.ThrowIfNull(start);
        var slot = new Slot();
        return Register(new Thread(() => Scheduler.RunBody(slot, () => start())) { IsBackground = true }, slot);
    }

    public static Thread NewThread(ThreadStart start, int maxStackSize, string site)
    {
        ArgumentNullException.ThrowIfNull(start);
        var slot = new Slot();
        return Register(new Thread(() => Scheduler.RunBody(slot, () => start()), maxStackSize) { IsBackground = true }, slot);
    }

    public static Thread NewThread(ParameterizedThreadStart start, string site)
    {
        ArgumentNullException.ThrowIfNull(start);
        var slot = new Slot();
        return Register(new Thread(o => Scheduler.RunBody(slot, () => start(o))) { IsBackground = true }, slot);
    }

    public static Thread NewThread(ParameterizedThreadStart start, int maxStackSize, string site)
    {
        ArgumentNullException.ThrowIfNull(start);
        var slot = new Slot();
        return Register(new Thread(o => Scheduler.RunBody(slot, () => start(o)), maxStackSize) { IsBackground = true }, slot);
    }

    /// <summary>Replaces <c>thread.Start()</c>. A scheduling point.</summary>
    public static void ThreadStart(Thread thread, string site)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Start(thread, thread.Start, site);
    }

    public static void ThreadStart(Thread thread, object? parameter, string site)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Start(thread, () => thread.Start(parameter), site);
    }

    public static void ThreadUnsafeStart(Thread thread, string site)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Start(thread, thread.UnsafeStart, site);
    }

    public static void ThreadUnsafeStart(Thread thread, object? parameter, string site)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Start(thread, () => thread.UnsafeStart(parameter), site);
    }

    /// <summary>Replaces <c>thread.Join()</c>. A scheduling point, enabled once the thread has ended.</summary>
    public static void ThreadJoin(Thread thread, string site) => Join(thread, Timeout.Infinite, site);

    /// <summary>
    /// A timed join goes ahead when the thread has ended, or when its deadline on the virtual clock is the
    /// earliest; then it returns false.
    /// </summary>
    public static bool ThreadJoin(Thread thread, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return Join(thread, millisecondsTimeout, site);
    }

    public static bool ThreadJoin(Thread thread, TimeSpan timeout, string site) =>
        Join(thread, Milliseconds(timeout, nameof(timeout)), site);

    private static Thread Register(Thread thread, Slot slot)
    {
        Slots.Add(thread, slot);
        return thread;
    }

    private static void Start(Thread thread, Action start, string site)
    {
        if (Scheduler.Current is not { Run: { } run } me)
        {
            start();
            return;
        }

        if (!Slots.TryGetValue(thread, out var slot))
        {
            run.ToolFailure($"{me} started a thread at {site} that was not created in rewritten code, so it can't be managed");
            start();
            return;
        }

        if (slot.Managed is not null)
        {
            // Already started: the real Start throws ThreadStateException, as it should.
            start();
            return;
        }

        var step = run.Schedule(me, _ => Operation.Start(site));
        run.StartChild(slot, step.Started!, thread, start);
    }

    private static bool Join(Thread thread, int millisecondsTimeout, string site)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return thread.Join(millisecondsTimeout);
        }

        if (!Slots.TryGetValue(thread, out var slot) || slot.Managed is not { } target || target.Run != run)
        {
            run.ToolFailure($"{me} joins a thread at {site} that this run does not manage");
            return thread.Join(millisecondsTimeout);
        }

        var step = run.Schedule(me, _ => Operation.Join(target, millisecondsTimeout, site));
        if (step.Result)
        {
            // The thread has ended in the model; only the end of its wrapper is left to run.
            thread.Join();
        }

        return step.Result;
    }
}
