using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>
/// The result of letting a picked thread do its pending operation.
/// </summary>
/// <param name="Event">The line to log.</param>
/// <param name="Result">
/// What the real call returns: false for a <c>TryEnter</c> that found the monitor busy, a <c>Wait</c>
/// that timed out, or a timed <c>Join</c> on a thread that has not ended. True otherwise.
/// </param>
/// <param name="Started">For START, the new thread's state.</param>
public sealed record Step(LogEvent Event, bool Result, ManagedThread? Started = null);

/// <summary>
/// Everything the scheduler knows about a run: the threads, the objects they touched, and the
/// rules for when a paused thread may go ahead. It has no real threads in it, so every rule can be
/// tested on its own; the runtime calls it while it holds the turn.
/// </summary>
public sealed class SchedulerModel
{
    private readonly List<ManagedThread> _threads = [];
    private readonly Dictionary<object, int> _objectIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, MonitorState> _monitors = [];

    /// <summary>All threads in id order, ended ones included.</summary>
    public IReadOnlyList<ManagedThread> Threads => _threads;

    public bool AllEnded => _threads.All(t => t.Ended);

    /// <summary>Registers a new managed thread. The first one is T0.</summary>
    public ManagedThread AddThread()
    {
        var thread = new ManagedThread(_threads.Count);
        _threads.Add(thread);
        return thread;
    }

    /// <summary>The object's id (<c>@n</c>), given out the first time the run touches it.</summary>
    public int ObjectId(object obj)
    {
        if (!_objectIds.TryGetValue(obj, out var id))
        {
            id = _objectIds.Count;
            _objectIds.Add(obj, id);
        }

        return id;
    }

    public MonitorState MonitorOf(object obj)
    {
        var id = ObjectId(obj);
        if (!_monitors.TryGetValue(id, out var monitor))
        {
            monitor = new MonitorState(id);
            _monitors.Add(id, monitor);
        }

        return monitor;
    }

    /// <summary>Marks the thread as paused at <paramref name="operation"/>.</summary>
    public void Pause(ManagedThread thread, Operation operation)
    {
        if (thread.Ended || thread.IsPaused)
        {
            throw new InvalidOperationException($"{thread} cannot pause: it is {(thread.Ended ? "ended" : "already paused")}");
        }

        thread.Pending = operation;
    }

    /// <summary>Paused threads whose operation can go ahead now, sorted by id.</summary>
    public IReadOnlyList<ManagedThread> Enabled() => _threads.Where(IsEnabled).ToList();

    public bool IsEnabled(ManagedThread thread) => !thread.Ended && thread.Pending is { } op && op.Kind switch
    {
        EventKind.MEnter => op.Monitor!.IsFreeFor(thread),
        EventKind.Wake => op.Monitor!.IsFree && (op.Timed || op.Monitor.IsPulsed(thread)),
        EventKind.Join => op.Timed || op.Thread!.Ended,
        EventKind.Begin or EventKind.Start or EventKind.MTry or EventKind.VRead or EventKind.VWrite or EventKind.Atomic => true,
        _ => throw new InvalidOperationException($"{thread} is paused at {op.Kind}, which is not a scheduling point"),
    };

    /// <summary>
    /// Lets the picked thread do its pending operation in the model, and returns the event to log.
    /// </summary>
    /// <param name="thread">The picked thread; it must be enabled.</param>
    /// <param name="enabledCount">How many threads it was picked from, for the log's <c>of N</c>.</param>
    public Step Apply(ManagedThread thread, int enabledCount)
    {
        if (!IsEnabled(thread))
        {
            throw new InvalidOperationException($"{thread} was picked but is not enabled");
        }

        var op = thread.Pending!;
        thread.Pending = null;
        var result = true;
        var target = op.Target;
        ManagedThread? started = null;
        bool busy = false, timeout = false;

        switch (op.Kind)
        {
            case EventKind.Start:
                started = AddThread();
                target = started.Name;
                break;
            case EventKind.MEnter:
                op.Monitor!.Enter(thread);
                break;
            case EventKind.MTry:
                busy = !op.Monitor!.IsFreeFor(thread);
                if (!busy)
                {
                    op.Monitor.Enter(thread);
                }

                result = !busy;
                break;
            case EventKind.Wake:
                result = op.Monitor!.Wake(thread);
                timeout = !result;
                break;
            case EventKind.Join:
                result = op.Thread!.Ended;
                timeout = !result;
                break;
        }

        var choice = new Choice(Of: enabledCount, Busy: busy, Timeout: timeout);
        return new Step(new LogEvent(thread.Id, op.Kind, target, op.Site, choice), result, started);
    }

    // The operations below are not scheduling points: the thread does them while it has the turn.

    public LogEvent Exit(ManagedThread thread, object obj, string site)
    {
        var monitor = MonitorOf(obj);
        monitor.Exit(thread);
        return Event(thread, EventKind.MExit, monitor.Name, site);
    }

    /// <summary>
    /// Releases the monitor and makes the thread wait on it. Its pending operation becomes WAKE,
    /// which is enabled once it is pulsed (or at any time, for a timed wait) and the monitor is free.
    /// </summary>
    public LogEvent Wait(ManagedThread thread, object obj, bool timed, string site)
    {
        var monitor = MonitorOf(obj);
        monitor.Wait(thread);
        thread.Pending = Operation.Wake(monitor, timed, site);
        return Event(thread, EventKind.Wait, monitor.Name, site);
    }

    /// <summary>
    /// Moves one waiting thread to pulsed. When several are waiting, the strategy picks which one,
    /// and the log records it as <c>wakes Tn</c>.
    /// </summary>
    public LogEvent Pulse(ManagedThread thread, object obj, IStrategy strategy, string site)
    {
        var monitor = MonitorOf(obj);
        RequireOwner(thread, monitor, "pulse");
        var waiters = monitor.Unpulsed;
        int? wakes = null;
        if (waiters.Count == 1)
        {
            monitor.Pulse(waiters[0]);
        }
        else if (waiters.Count > 1)
        {
            var picked = strategy.PickWaiter(waiters);
            if (!waiters.Contains(picked))
            {
                throw new InvalidOperationException($"the strategy picked {picked}, which is not waiting on {monitor.Name}");
            }

            monitor.Pulse(picked);
            wakes = picked.Id;
        }

        return Event(thread, EventKind.Pulse, monitor.Name, site, new Choice(Wakes: wakes));
    }

    public LogEvent PulseAll(ManagedThread thread, object obj, string site)
    {
        var monitor = MonitorOf(obj);
        RequireOwner(thread, monitor, "pulse");
        foreach (var waiter in monitor.Unpulsed)
        {
            monitor.Pulse(waiter);
        }

        return Event(thread, EventKind.PulseAll, monitor.Name, site);
    }

    public LogEvent End(ManagedThread thread)
    {
        thread.Pending = null;
        thread.Ended = true;
        return Event(thread, EventKind.End, "", "");
    }

    /// <summary>
    /// One line per thread that has not ended, saying what it is stuck on. Used in deadlock reports.
    /// </summary>
    public IReadOnlyList<string> DescribeBlocked() =>
        _threads.Where(t => !t.Ended).Select(Describe).ToList();

    private string Describe(ManagedThread thread)
    {
        if (thread.Pending is not { } op)
        {
            return $"{thread} is running";
        }

        var at = op.Site.Length > 0 ? $" at {op.Site}" : "";
        var why = op.Kind switch
        {
            EventKind.MEnter => $"wants to enter {op.Monitor!.Name}, owned by {op.Monitor.Owner}",
            EventKind.Wake when !op.Timed && !op.Monitor!.IsPulsed(thread) => $"waits on {op.Monitor.Name} and was never pulsed",
            EventKind.Wake => $"wants {op.Monitor!.Name} back after waiting, but it is owned by {op.Monitor.Owner}",
            EventKind.Join => $"joins {op.Thread}, which has not ended",
            _ => $"is paused at {LogText.EventName(op.Kind)}",
        };

        return $"{thread} {why}{at}";
    }

    private static void RequireOwner(ManagedThread thread, MonitorState monitor, string what)
    {
        if (monitor.Owner != thread)
        {
            throw new InvalidOperationException($"{thread} cannot {what} {monitor.Name}: it is owned by {monitor.Owner?.Name ?? "nobody"}");
        }
    }

    private static LogEvent Event(ManagedThread thread, EventKind kind, string target, string site, Choice? choice = null) =>
        new(thread.Id, kind, target, site, choice ?? new Choice());
}
