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
/// <param name="Completes">
/// For a <c>Lock</c>, semaphore, reader/writer lock or event operation that went ahead: the operation
/// to pass to <see cref="SchedulerModel.Complete"/> once the real call has returned. The model changes
/// only then, so a real call that throws leaves it as it was.
/// </param>
/// <param name="Index">For a TWAITANY that returned, the index of the first complete task in its list.</param>
public sealed record Step(LogEvent Event, bool Result, ManagedThread? Started = null, Operation? Completes = null, int? Index = null);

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
    private readonly Dictionary<int, MonitorState> _locks = [];
    private readonly Dictionary<int, SemaphoreState> _semaphores = [];
    private readonly Dictionary<int, RwLockState> _rwLocks = [];
    private readonly Dictionary<int, EventState> _events = [];
    private readonly Dictionary<int, TimerState> _timers = [];
    private readonly Dictionary<int, TaskState> _tasks = [];

    /// <summary>All threads in id order, ended ones included.</summary>
    public IReadOnlyList<ManagedThread> Threads => _threads;

    public bool AllEnded => _threads.All(t => t.Ended);

    /// <summary>
    /// Every thread has ended, except timer threads. Those don't keep a run alive, so the run is over and
    /// their pending firings are dropped.
    /// </summary>
    public bool IsOver => _threads.All(t => t.Ended || t.IsTimer);

    /// <summary>
    /// The virtual clock, in milliseconds since the run began. It moves only when a thread is picked to
    /// time out, and then to that thread's deadline.
    /// </summary>
    public long Now { get; private set; }

    /// <summary>
    /// The earliest deadline of any paused thread that could time out now, or null if there is none. A
    /// wait whose monitor another thread holds can't finish timing out, because it has to take the
    /// monitor back first; it doesn't hold back later deadlines, such as the holder's own sleep.
    /// </summary>
    public long? EarliestDeadline => _threads.Where(CanTimeOut).Min(t => t.Deadline);

    private static bool CanTimeOut(ManagedThread thread) =>
        !thread.Ended
        && thread.Deadline is not null
        && thread.Pending is { } op
        && (op.Kind != EventKind.Wake || op.Monitor!.IsFree);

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

    public MonitorState MonitorOf(object obj) => StateOf(_monitors, obj, id => new MonitorState(id));

    /// <summary>The model of a <c>System.Threading.Lock</c>. It is kept apart from the object's monitor.</summary>
    public MonitorState LockOf(object lockObject) => StateOf(_locks, lockObject, id => new MonitorState(id));

    /// <summary>
    /// The model of a <c>SemaphoreSlim</c>. <paramref name="currentCount"/> is read from the real
    /// semaphore and used only the first time: nothing has touched it through a hook before then.
    /// </summary>
    public SemaphoreState SemaphoreOf(object semaphore, int currentCount) =>
        StateOf(_semaphores, semaphore, id => new SemaphoreState(id, currentCount));

    public RwLockState RwLockOf(object rwLock) => StateOf(_rwLocks, rwLock, id => new RwLockState(id));

    /// <summary>The model of a <c>ManualResetEventSlim</c>; <paramref name="isSet"/> is used the first time only.</summary>
    public EventState EventOf(object manualResetEvent, bool isSet) =>
        StateOf(_events, manualResetEvent, id => new EventState(id, isSet));

    /// <summary>The model of a <c>Timer</c>; the due time and period are used the first time only, when it is made.</summary>
    public TimerState TimerOf(object timer, int dueTime = Timeout.Infinite, int period = Timeout.Infinite) =>
        StateOf(_timers, timer, id => new TimerState(id, dueTime, period));

    /// <summary>
    /// The model of a <c>Task</c>. <paramref name="isComplete"/> reads the real task, and is kept from the
    /// first call only.
    /// </summary>
    public TaskState TaskOf(object task, Func<bool> isComplete) => StateOf(_tasks, task, id => new TaskState(id, isComplete));

    private TState StateOf<TState>(Dictionary<int, TState> states, object obj, Func<int, TState> create)
    {
        var id = ObjectId(obj);
        if (!states.TryGetValue(id, out var state))
        {
            state = create(id);
            states.Add(id, state);
        }

        return state;
    }

    /// <summary>Marks the thread as paused at <paramref name="operation"/>.</summary>
    public void Pause(ManagedThread thread, Operation operation)
    {
        if (thread.Ended || thread.IsPaused)
        {
            throw new InvalidOperationException($"{thread} cannot pause: it is {(thread.Ended ? "ended" : "already paused")}");
        }

        SetPending(thread, operation);
    }

    /// <summary>Makes the operation pending, turning its timeout into a deadline on the virtual clock.</summary>
    private void SetPending(ManagedThread thread, Operation operation)
    {
        thread.Pending = operation;
        if (operation is { Kind: EventKind.Sleep, Resource: TimerState timer })
        {
            timer.Fired(Now);
            thread.Deadline = timer.Due;
            return;
        }

        thread.Deadline = operation.Timed ? Now + operation.Timeout : null;
    }

    /// <summary>Paused threads whose operation can go ahead now, sorted by id.</summary>
    public IReadOnlyList<ManagedThread> Enabled()
    {
        var earliest = EarliestDeadline;
        return _threads.Where(t => IsEnabled(t, earliest)).ToList();
    }

    /// <summary>
    /// Whether the thread may go ahead: either what it waits for is there, or its deadline is the
    /// earliest of all, so it may time out. Deadlines fire in order, but a timeout can still win over
    /// work that is ready, as on a busy machine.
    /// </summary>
    public bool IsEnabled(ManagedThread thread) => IsEnabled(thread, EarliestDeadline);

    private bool IsEnabled(ManagedThread thread, long? earliest) =>
        !thread.Ended && thread.Pending is { } op && (IsReady(thread, op) || (CanTimeOut(thread) && thread.Deadline == earliest));

    /// <summary>Whether the operation can go ahead without timing out.</summary>
    private bool IsReady(ManagedThread thread, Operation op) => op.Kind switch
    {
        EventKind.MEnter or EventKind.MTry or EventKind.LEnter or EventKind.LTry => op.Monitor!.IsFreeFor(thread),
        EventKind.Wake => op.Monitor!.IsFree && op.Monitor.IsPulsed(thread),
        EventKind.Join => op.Thread!.Ended,
        EventKind.SWait or EventKind.REnter or EventKind.UEnter or EventKind.WEnter or EventKind.EWait => IsAvailable(thread, op),
        EventKind.Sleep => op.Resource is TimerState { Disposed: true },
        EventKind.TWait => ((TaskState)op.Resource!).IsComplete,
        EventKind.TWaitAll => op.Tasks!.All(t => t.IsComplete),
        EventKind.TWaitAny => op.Tasks!.Any(t => t.IsComplete),
        EventKind.SWaitAsync => true,
        EventKind.Begin or EventKind.Start or EventKind.VRead or EventKind.VWrite or EventKind.Atomic => true,
        _ => throw new InvalidOperationException($"{thread} is paused at {op.Kind}, which is not a scheduling point"),
    };

    /// <summary>Whether a semaphore, reader/writer lock or event lets the thread through right now.</summary>
    private bool IsAvailable(ManagedThread thread, Operation op) => op.Resource switch
    {
        SemaphoreState s => s.Count > 0,
        RwLockState rw => rw.Allows(thread, op.Mode!.Value, WriterWaiting(rw, thread)),
        EventState e => e.IsSet,
        _ => throw new InvalidOperationException($"{LogText.EventName(op.Kind)} has no semaphore, reader/writer lock or event"),
    };

    /// <summary>
    /// Whether a thread other than <paramref name="except"/> is blocked entering write mode. The real lock
    /// makes new readers wait behind such a writer. A writer that could go ahead now isn't blocked yet:
    /// it hasn't reached the real lock, so either order can happen.
    /// </summary>
    private bool WriterWaiting(RwLockState rwLock, ManagedThread except) => _threads.Any(t =>
        t != except
        && !t.Ended
        && t.Pending is { Kind: EventKind.WEnter } op
        && op.Resource == rwLock
        && !rwLock.Allows(t, RwMode.Write, writerWaiting: false));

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
        var ready = IsReady(thread, op);
        long? clock = null;
        if (!ready && thread.Deadline is { } deadline && deadline > Now)
        {
            Now = deadline;
            clock = Now;
        }

        thread.Pending = null;
        thread.Deadline = null;
        var result = true;
        var target = op.Target;
        ManagedThread? started = null;
        Operation? completes = null;
        int? index = null;
        bool busy = false, timeout = false;

        switch (op.Kind)
        {
            case EventKind.Start:
                started = AddThread();
                target = started.Name;
                if (op.Resource is TimerState newTimer)
                {
                    started.IsTimer = true;
                    newTimer.Thread = started;
                    newTimer.Start(Now);
                }

                break;
            case EventKind.Sleep when op.Resource is TimerState timer:
                // Disposed: the thread ends. Otherwise the timer fires and the thread runs the callback.
                result = !ready;
                if (result)
                {
                    timer.Fire();
                }

                break;
            case EventKind.MEnter:
                op.Monitor!.Enter(thread, op.Site);
                break;
            case EventKind.MTry:
                busy = !ready;
                if (ready)
                {
                    op.Monitor!.Enter(thread, op.Site);
                }

                result = ready;
                break;
            case EventKind.Wake:
                // A wait that times out still takes the monitor back first; it is free, or it couldn't be picked.
                result = op.Monitor!.Wake(thread, op.Site);
                timeout = !result;
                break;
            case EventKind.Join:
                result = ready;
                timeout = !ready;
                break;
            case EventKind.LEnter:
                completes = op;
                break;
            case EventKind.LTry:
                busy = !ready;
                result = ready;
                completes = ready ? op : null;
                break;
            case EventKind.TWait or EventKind.TWaitAll:
                result = ready;
                timeout = !ready;
                break;
            case EventKind.TWaitAny:
                result = ready;
                timeout = !ready;
                index = ready ? op.Tasks!.ToList().FindIndex(t => t.IsComplete) : null;
                break;
            case EventKind.SWaitAsync:
                var semaphore = (SemaphoreState)op.Resource!;
                busy = semaphore.Count == 0;
                result = !busy;
                if (busy)
                {
                    semaphore.Enqueue(new AsyncWaiter(op.Waiter!, thread, op.Site));
                }
                else
                {
                    completes = op;
                }

                break;
            case EventKind.SWait or EventKind.REnter or EventKind.UEnter or EventKind.WEnter or EventKind.EWait:
                result = ready;
                timeout = !ready;
                completes = ready ? op : null;
                break;
        }

        var choice = new Choice(Of: enabledCount, Busy: busy, Timeout: timeout, Clock: clock, Index: index);
        return new Step(new LogEvent(thread.Id, op.Kind, target, op.Site, choice), result, started, completes, index);
    }

    /// <summary>
    /// Records that the real call of a step's <see cref="Step.Completes"/> operation returned: the thread
    /// now holds the lock, the permit or the read/write mode. Waiting on an event changes nothing.
    /// </summary>
    public void Complete(ManagedThread thread, Operation op)
    {
        switch (op.Resource)
        {
            case MonitorState lockState when op.Kind is EventKind.LEnter or EventKind.LTry:
                lockState.Enter(thread, op.Site);
                break;
            case SemaphoreState semaphore when op.Kind is EventKind.SWait or EventKind.SWaitAsync:
                semaphore.Take(thread, op.Site);
                break;
            case RwLockState rwLock when op.Mode is { } mode:
                rwLock.Enter(thread, mode, op.Site);
                break;
            case EventState when op.Kind == EventKind.EWait:
                break;
            default:
                throw new InvalidOperationException($"{LogText.EventName(op.Kind)} has nothing to complete");
        }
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
    /// which is enabled once it is pulsed and the monitor is free. A timed wait may also wake when its
    /// deadline is the earliest, as long as the monitor is free.
    /// </summary>
    public LogEvent Wait(ManagedThread thread, object obj, int timeout, string site)
    {
        var monitor = MonitorOf(obj);
        monitor.Wait(thread);
        SetPending(thread, Operation.Wake(monitor, timeout, site));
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

    // Each of these runs after the real call returned, so a call that throws (exiting a lock that
    // isn't held, releasing a full semaphore) never reaches the model.

    public LogEvent LockExit(ManagedThread thread, object lockObject, string site)
    {
        var lockState = LockOf(lockObject);
        lockState.Exit(thread);
        return Event(thread, EventKind.LExit, lockState.Name, site);
    }

    /// <summary>Gives permits back. The target is <c>@n</c>, or <c>@n +k</c> for more than one permit.</summary>
    public LogEvent SemaphoreRelease(ManagedThread thread, object semaphore, int currentCount, int permits, string site)
    {
        var state = SemaphoreOf(semaphore, currentCount);
        state.Release(thread, permits);
        var target = permits == 1 ? state.Name : $"{state.Name} +{LogText.Int(permits)}";
        return Event(thread, EventKind.SRelease, target, site);
    }

    /// <summary>
    /// After a release: hands the free permits to async waiters, oldest first, keeping one for each thread
    /// blocked in <c>Wait</c> on the semaphore, as the real semaphore does. The runtime takes each served
    /// waiter's permit from the real semaphore and completes its task.
    /// </summary>
    public IReadOnlyList<AsyncWaiter> ServeAsyncWaiters(object semaphore, int currentCount)
    {
        var state = SemaphoreOf(semaphore, currentCount);
        var blocked = _threads.Count(t => !t.Ended && t.Pending is { Kind: EventKind.SWait } op && op.Resource == state);
        return state.ServeAsyncWaiters(blocked);
    }

    /// <summary>A <c>WaitAsync</c> timed out: takes it off the queue. False if it got a permit first.</summary>
    public bool AsyncWaitTimedOut(object semaphore, int currentCount, object token) =>
        SemaphoreOf(semaphore, currentCount).Remove(token);

    public LogEvent RwExit(ManagedThread thread, object rwLock, RwMode mode, string site)
    {
        var state = RwLockOf(rwLock);
        state.Exit(thread, mode);
        return Event(thread, Operation.RwExitKind(mode), state.Name, site);
    }

    public LogEvent EventSet(ManagedThread thread, object manualResetEvent, bool isSet, string site)
    {
        var state = EventOf(manualResetEvent, isSet);
        state.Set();
        return Event(thread, EventKind.ESet, state.Name, site);
    }

    public LogEvent EventReset(ManagedThread thread, object manualResetEvent, bool isSet, string site)
    {
        var state = EventOf(manualResetEvent, isSet);
        state.Reset();
        return Event(thread, EventKind.EReset, state.Name, site);
    }

    /// <summary><c>timer.Change(due, period)</c>. Not a scheduling point; the timer's thread gets the new deadline.</summary>
    public LogEvent TimerChange(ManagedThread thread, object timerObject, int dueTime, int period, string site)
    {
        var timer = TimerOf(timerObject);
        timer.Change(Now, dueTime, period);
        UpdateTimerThread(timer);
        return Event(thread, EventKind.TChange, timer.Describe(Now), site);
    }

    /// <summary><c>timer.Dispose()</c>. The timer's thread can go ahead and end.</summary>
    public LogEvent TimerStop(ManagedThread thread, object timerObject, string site)
    {
        var timer = TimerOf(timerObject);
        timer.Dispose();
        UpdateTimerThread(timer);
        return Event(thread, EventKind.TStop, timer.Name, site);
    }

    private static void UpdateTimerThread(TimerState timer)
    {
        if (timer.Thread is { Pending: { Kind: EventKind.Sleep, Resource: TimerState waitingOn } } thread && waitingOn == timer)
        {
            thread.Deadline = timer.Due;
        }
    }

    /// <summary>
    /// A task was queued to the run's task scheduler: it gets a new thread of its own, which runs it.
    /// Not a scheduling point; the new thread pauses at BEGIN, so when the task starts is a decision.
    /// </summary>
    public (ManagedThread Runner, LogEvent Event) Queue(ManagedThread thread, TaskState task, string site)
    {
        var runner = AddThread();
        task.Runner = runner;
        return (runner, Event(thread, EventKind.Queue, $"{runner.Name} task {task.Name}", site));
    }

    /// <summary>The strategy decided whether a continuation runs inline on <paramref name="thread"/>.</summary>
    public LogEvent Continue(ManagedThread thread, TaskState task, bool inline, string site) =>
        Event(thread, EventKind.Cont, $"task {task.Name}", site, new Choice(Inline: inline));

    public LogEvent End(ManagedThread thread)
    {
        thread.Pending = null;
        thread.Deadline = null;
        thread.Ended = true;
        return Event(thread, EventKind.End, "", "");
    }

    /// <summary>
    /// Why no thread can go ahead: a wait-for graph with an edge from each blocked thread to each thread
    /// holding what it waits for, and the shortest cycle in it. Cycles are searched from each thread in
    /// id order and the first shortest one wins, so the report is the same on every run.
    /// </summary>
    public DeadlockReport Deadlock()
    {
        var blocked = _threads.Where(t => !t.Ended && t.Pending is not null).ToList();
        var edges = blocked.ToDictionary(t => t.Id, WaitsFor);
        var cycle = ShortestCycle(blocked.Select(t => t.Id).ToList(), edges);

        var links = new List<CycleLink>();
        for (var i = 0; i < cycle.Count; i++)
        {
            var thread = _threads[cycle[i]];
            var previous = _threads[cycle[(i - 1 + cycle.Count) % cycle.Count]];
            var held = previous.Pending!.Kind == EventKind.Join ? null : previous.Pending.Resource;
            links.Add(new CycleLink(thread.Id, held?.Name, held?.HeldSince(thread), Wants(thread.Pending!), thread.Pending!.Site));
        }

        var lines = _threads.Where(t => !t.Ended)
            .Select(t => new BlockedThread(t.Id, t.Pending is { } op ? Wants(op) : "is running", t.Pending?.Site ?? "", edges.GetValueOrDefault(t.Id, []), Describe(t)))
            .ToList();
        return new DeadlockReport(links, lines);
    }

    /// <summary>The threads holding what <paramref name="thread"/> waits for, in id order, without itself.</summary>
    private IReadOnlyList<int> WaitsFor(ManagedThread thread)
    {
        var op = thread.Pending!;
        IEnumerable<ManagedThread?> holders = op.Kind switch
        {
            EventKind.MEnter or EventKind.MTry or EventKind.LEnter or EventKind.LTry => [op.Monitor!.Owner],
            EventKind.Wake when op.Monitor!.IsPulsed(thread) || op.Timed => [op.Monitor.Owner],
            EventKind.Join => [op.Thread],
            EventKind.SWait => ((SemaphoreState)op.Resource!).Holders,
            EventKind.REnter or EventKind.UEnter or EventKind.WEnter => RwBlockers(thread, (RwLockState)op.Resource!, op.Mode!.Value),
            _ => [],
        };

        return holders.OfType<ManagedThread>().Where(h => h != thread).Select(h => h.Id).Distinct().Order().ToList();
    }

    private IEnumerable<ManagedThread?> RwBlockers(ManagedThread thread, RwLockState rwLock, RwMode mode)
    {
        yield return rwLock.Writer;
        if (mode != RwMode.Read)
        {
            yield return rwLock.Upgradeable;
        }

        if (mode == RwMode.Write)
        {
            foreach (var reader in rwLock.Readers)
            {
                yield return reader;
            }
        }
        else if (rwLock.Writer is null && (mode == RwMode.Read || rwLock.Upgradeable is null))
        {
            // Held back by a writer that is waiting for the lock.
            foreach (var other in _threads.Where(t => t != thread && !t.Ended && t.Pending is { Kind: EventKind.WEnter } w && w.Resource == rwLock))
            {
                yield return other;
            }
        }
    }

    /// <summary>
    /// The shortest cycle in the graph, starting at its first thread in id order that has one; empty if
    /// there is none. A breadth-first search from each thread finds the shortest way back to it.
    /// </summary>
    private static List<int> ShortestCycle(IReadOnlyList<int> nodes, Dictionary<int, IReadOnlyList<int>> edges)
    {
        List<int> best = [];
        foreach (var start in nodes)
        {
            var parent = new Dictionary<int, int>();
            var queue = new Queue<int>([start]);
            var found = false;
            while (queue.Count > 0 && !found)
            {
                var node = queue.Dequeue();
                foreach (var next in edges.GetValueOrDefault(node, []))
                {
                    if (next == start)
                    {
                        parent[start] = node;
                        found = true;
                        break;
                    }

                    if (edges.ContainsKey(next) && parent.TryAdd(next, node))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            if (!found)
            {
                continue;
            }

            var path = new List<int>();
            var at = parent[start];
            while (at != start)
            {
                path.Add(at);
                at = parent[at];
            }

            path.Add(start);
            path.Reverse();
            if (best.Count == 0 || path.Count < best.Count)
            {
                best = path;
            }
        }

        return best;
    }

    /// <summary>What the operation waits for, the way a report says it.</summary>
    private static string Wants(Operation op) => op.Kind switch
    {
        EventKind.Join => $"joins {op.Thread}",
        EventKind.Wake => $"wants {op.Resource!.Name} back after waiting",
        EventKind.SWait => $"waits on {op.Resource!.Name}",
        EventKind.EWait => $"waits on {op.Resource!.Name}",
        EventKind.REnter or EventKind.UEnter or EventKind.WEnter => $"wants {op.Mode!.Value.ToString().ToLowerInvariant()} mode of {op.Resource!.Name}",
        EventKind.Sleep when op.Resource is { } timer => $"is the thread of timer {timer.Name}, which is not due",
        EventKind.Sleep => "sleeps forever",
        _ when op.Resource is { } r => $"wants {r.Name}",
        _ => $"is paused at {LogText.EventName(op.Kind)}",
    };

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
            EventKind.LEnter => $"wants to enter {op.Monitor!.Name}, owned by {op.Monitor.Owner}",
            EventKind.SWait => $"waits on {op.Resource!.Name}, which has no permits left",
            EventKind.REnter or EventKind.UEnter or EventKind.WEnter => $"wants {op.Mode!.Value.ToString().ToLowerInvariant()} mode of {op.Resource!.Name}, {DescribeBlocker(thread, (RwLockState)op.Resource, op.Mode.Value)}",
            EventKind.EWait => $"waits on {op.Resource!.Name}, which is not set",
            EventKind.Sleep when op.Resource is { } timer => $"is the thread of timer {timer.Name}, which is not due",
            EventKind.Sleep => "sleeps forever",
            _ => $"is paused at {LogText.EventName(op.Kind)}",
        };

        return $"{thread} {why}{at}";
    }

    /// <summary>What keeps a thread out of a reader/writer lock: the holders in its way, or a waiting writer.</summary>
    private static string DescribeBlocker(ManagedThread thread, RwLockState rwLock, RwMode mode)
    {
        var parts = new List<string>();
        if (rwLock.Writer is { } writer && writer != thread)
        {
            parts.Add($"written by {writer}");
        }

        if (mode != RwMode.Read && rwLock.Upgradeable is { } upgradeable && upgradeable != thread)
        {
            parts.Add($"upgradeable by {upgradeable}");
        }

        var readers = rwLock.Readers.Where(r => r != thread).ToList();
        if (mode == RwMode.Write && readers.Count > 0)
        {
            parts.Add($"read by {string.Join(", ", readers)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "behind a writer that is waiting for it";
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
