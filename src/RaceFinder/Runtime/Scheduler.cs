using System.Diagnostics;
using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>
/// Runs a program once under full control of thread order. Exactly one of the controller (the thread
/// that called <see cref="Run"/>) and the managed threads has the turn at any moment; all the others
/// wait on the scheduler's lock. Everything here happens under that one lock, so the model, the log
/// and the handoff can't get out of step with each other.
/// </summary>
public sealed class Scheduler
{
    private static readonly object RunLock = new();
    private static volatile Scheduler? s_active;

    [ThreadStatic]
    private static ManagedThread? t_current;

    private readonly object _sync = new();
    private readonly SchedulerModel _model = new();
    private readonly List<LogEvent> _events = [];
    private readonly IStrategy _strategy;
    private readonly RunOptions _options;

    // Null while the controller has the turn.
    private ManagedThread? _turn;
    private Outcome? _failure;
    private DeadlockReport? _deadlock;
    private volatile bool _aborting;
    private volatile bool _finished;

    private Scheduler(IStrategy strategy, RunOptions options)
    {
        _strategy = strategy;
        _options = options;
        Tasks = new RunTaskScheduler(this);
    }

    /// <summary>The run's task scheduler. Every managed thread runs inside it.</summary>
    internal RunTaskScheduler Tasks { get; }

    /// <summary>The run in progress, if any. Only one run is active per process.</summary>
    internal static Scheduler? Active => s_active;

    internal bool IsAborting => _aborting;

    /// <summary>
    /// Runs one instance of the program, made by <paramref name="factory"/> on thread T0, and returns
    /// how it ended. Runs from different threads are serialized.
    /// </summary>
    public static RunReport Run(Func<IConcurrentProgram> factory, IStrategy strategy, RunOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(strategy);
        if (t_current is not null)
        {
            throw new InvalidOperationException("a run cannot be started from a thread the race finder manages");
        }

        lock (RunLock)
        {
            var scheduler = new Scheduler(strategy, options ?? new RunOptions());
            s_active = scheduler;
            try
            {
                var outcome = scheduler.Control(() => factory().Run());
                return new RunReport(outcome, scheduler._events.ToArray(), scheduler._deadlock);
            }
            finally
            {
                scheduler._finished = true;
                s_active = null;
            }
        }
    }

    /// <summary>
    /// The managed thread the caller is running on, if hooks should schedule it. Null means "do the
    /// real operation": there is no run, the thread belongs to a run that is over, or it is inside a
    /// static constructor. A thread the run doesn't know is reported as a tool error.
    /// </summary>
    internal static ManagedThread? Current
    {
        get
        {
            var active = s_active;
            if (active is null || Hooks.InStaticConstructor)
            {
                return null;
            }

            var me = t_current;
            if (me is null)
            {
                active.Fail(ToolError(Thread.CurrentThread.IsThreadPoolThread
                    ? $"thread pool thread {Environment.CurrentManagedThreadId} ran rewritten code during a run, at {Sites.OfCaller()}; framework code that queues continuations to the pool itself (such as Channel<T> or Task.WaitAsync(TimeSpan)) is the likely cause"
                    : $"unmanaged thread {Environment.CurrentManagedThreadId} ran rewritten code during a run"));
                return null;
            }

            return me.Run == active && !active._finished ? me : null;
        }
    }

    // ---- Controller ----

    private Outcome Control(Action body)
    {
        lock (_sync)
        {
            var t0 = _model.AddThread();
            t0.Run = this;
            t0.Thread = NewRealThread(new Slot { Managed = t0 }, body);
            t0.Thread.Start();

            var outcome = WaitUntil(() => t0.IsPaused || t0.Ended)
                ? Loop()
                : ToolError("watchdog: T0 did not reach BEGIN");

            return Stop(outcome);
        }
    }

    private Outcome Loop()
    {
        while (true)
        {
            if (!WaitUntil(() => _turn is null))
            {
                return ToolError($"watchdog: {_turn} did not pause or end within {_options.Watchdog.TotalSeconds:0.###} s, after {LastEvent()}");
            }

            if (_failure is { } failure)
            {
                return failure;
            }

            if (_model.IsOver)
            {
                // Timer threads may still be waiting to fire; they don't keep the run alive.
                return Finish();
            }

            var enabled = _model.Enabled();
            if (enabled.Count == 0)
            {

                _deadlock = _model.Deadlock();
                return new Outcome(OutcomeKind.FailDeadlock, Message: _deadlock.ToString());
            }

            if (_events.Count >= _options.MaxSteps)
            {
                return new Outcome(OutcomeKind.FailStepLimit, Message: $"the run went past {_options.MaxSteps} events");
            }

            ManagedThread picked;
            try
            {
                picked = _strategy.PickThread(enabled);
            }
            catch (ReplayDivergedException e)
            {
                return ToolError(e.Message);
            }

            if (!enabled.Contains(picked))
            {
                return ToolError($"the strategy picked {picked}, which is not enabled");
            }

            var step = _model.Apply(picked, enabled.Count);
            if (step.Started is { } child)
            {
                child.Run = this;
            }

            Record(step.Event);
            picked.Granted = step;
            _turn = picked;
            Monitor.PulseAll(_sync);
        }
    }

    private Outcome Finish()
    {
        if (_strategy is ReplayStrategy replay)
        {
            try
            {
                replay.Finish();
            }
            catch (ReplayDivergedException e)
            {
                return ToolError(e.Message);
            }
        }

        return Outcome.Pass;
    }

    /// <summary>
    /// Ends the run: every paused thread is woken and throws <see cref="RunAbortedException"/> from
    /// its hook, and the controller waits for all of them to end. Events after this aren't logged,
    /// since the threads now unwind at the same time and in no fixed order.
    /// </summary>
    private Outcome Stop(Outcome outcome)
    {
        _aborting = true;
        Monitor.PulseAll(_sync);
        if (!WaitUntil(() => _model.AllEnded))
        {
            var stuck = string.Join(", ", _model.Threads.Where(t => !t.Ended));
            var why = outcome.Kind == OutcomeKind.ToolError ? outcome.Message + "\n" : $"after {Describe(outcome)}: ";
            return ToolError($"{why}threads still running after the run ended: {stuck}");
        }

        return outcome;
    }

    /// <summary>Waits on the lock until the condition holds. False if the watchdog ran out first.</summary>
    private bool WaitUntil(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            var left = _options.Watchdog - clock.Elapsed;
            if (left <= TimeSpan.Zero || !Monitor.Wait(_sync, left))
            {
                return condition();
            }
        }

        return true;
    }

    // ---- Managed threads ----

    /// <summary>
    /// Pauses the calling thread at a scheduling point and waits until the controller picks it.
    /// The operation is made under the lock, so it can use the model (for object ids).
    /// </summary>
    internal Step Schedule(ManagedThread me, Func<SchedulerModel, Operation> operation)
    {
        lock (_sync)
        {
            ThrowIfAborting();
            _model.Pause(me, operation(_model));
            return HandOff(me);
        }
    }

    /// <summary>Gives the turn back (if the caller has it) and waits to be granted. Call under the lock.</summary>
    private Step HandOff(ManagedThread me)
    {
        if (_turn == me)
        {
            _turn = null;
        }

        Monitor.PulseAll(_sync);
        while (_turn != me && !_aborting)
        {
            Monitor.Wait(_sync);
        }

        ThrowIfAborting();
        var step = me.Granted!;
        me.Granted = null;
        return step;
    }

    /// <summary>
    /// The body of every managed thread, T0 included. A thread first pauses at BEGIN, or at the slot's
    /// <see cref="Slot.First"/> operation: a timer's thread waits for its first firing right away, since the
    /// timer is armed the moment it is made.
    /// </summary>
    private void ThreadMain(ManagedThread me, Action body, Slot slot)
    {
        t_current = me;
        try
        {
            slot.FirstStep = Schedule(me, _ => slot.First ?? Operation.Begin());
            if (slot.IsTask)
            {
                // A task's own thread: the task keeps its exception, as it would on the thread pool.
                body();
            }
            else
            {
                Tasks.RunInPlace(body);
            }
        }
        catch (RunAbortedException)
        {
        }
        catch (Exception e)
        {
            Fail(new Outcome(OutcomeKind.FailException, me.Id, e.GetType().FullName, Sites.Of(e), e.Message));
        }
        finally
        {
            lock (_sync)
            {
                Record(_model.End(me));
                if (_turn == me)
                {
                    _turn = null;
                }

                Monitor.PulseAll(_sync);
            }

            t_current = null;
        }
    }

    /// <summary>
    /// The thread just did <c>START</c>: hand the new thread its state, start it, and wait until it
    /// is paused at BEGIN, so it is in the enabled set at the next decision.
    /// </summary>
    internal void StartChild(Slot slot, ManagedThread child, Thread thread, Action start)
    {
        // Thread.Start is a full fence, so the new thread sees both values.
        child.Thread = thread;
        slot.Managed = child;
        start();

        lock (_sync)
        {
            if (!WaitUntil(() => child.IsPaused || child.Ended || _aborting))
            {
                Fail(ToolError($"watchdog: {child} did not reach BEGIN"));
            }
        }
    }

    /// <summary>
    /// A task was queued to the run's scheduler. It gets a managed thread of its own, which pauses at
    /// BEGIN before the caller goes on, so when the task starts is a decision. Logged as QUEUE.
    /// </summary>
    internal void QueueTask(Task task)
    {
        var me = t_current;
        if (me is null || me.Run != this || _finished || Hooks.InStaticConstructor)
        {
            if (me is null && !_finished && s_active == this)
            {
                Fail(ToolError($"thread {Environment.CurrentManagedThreadId}, which the run does not manage, queued a task to the run's scheduler, at {Sites.OfCaller()}"));
            }

            // Outside the run: let the thread pool run it, so nothing waits forever.
            ThreadPool.UnsafeQueueUserWorkItem(_ => Tasks.Execute(task), null);
            return;
        }

        lock (_sync)
        {
            if (_aborting)
            {
                // The run is ending; the task never runs.
                return;
            }

            var (runner, e) = _model.Queue(me, _model.TaskOf(task, () => task.IsCompleted), Sites.OfCaller());
            runner.Run = this;
            Record(e);
            var thread = NewRealThread(new Slot { Managed = runner, IsTask = true }, () => Tasks.Execute(task));
            runner.Thread = thread;
            thread.Start();
            if (!WaitUntil(() => runner.IsPaused || runner.Ended || _aborting))
            {
                Fail(ToolError($"watchdog: {runner} did not reach BEGIN"));
            }
        }
    }

    /// <summary>
    /// The framework may run a continuation inline on the calling thread: the strategy decides, and the
    /// answer is logged as CONT. False runs it on a thread of its own, through <see cref="QueueTask"/>.
    /// </summary>
    internal bool PickInline(Task task)
    {
        var me = t_current;
        if (me is null || me.Run != this || _finished || Hooks.InStaticConstructor)
        {
            return false;
        }

        lock (_sync)
        {
            if (_aborting)
            {
                return false;
            }

            bool inline;
            try
            {
                inline = _strategy.PickInline(me);
            }
            catch (ReplayDivergedException e)
            {
                _failure ??= ToolError(e.Message);
                return false;
            }

            Record(_model.Continue(me, _model.TaskOf(task, () => task.IsCompleted), inline, Sites.OfCaller()));
            return inline;
        }
    }

    internal void Exited(ManagedThread me, object obj, string site)
    {
        lock (_sync)
        {
            if (_aborting)
            {
                // Unwinding: keep the model roughly right, but log nothing.
                var monitor = _model.MonitorOf(obj);
                if (monitor.Owner == me)
                {
                    _model.Exit(me, obj, site);
                }

                return;
            }

            Guard(() => Record(_model.Exit(me, obj, site)));
        }
    }

    /// <summary>
    /// The real call of a granted step returned: let the model catch up (the thread now holds the lock,
    /// the permit or the read/write mode). A real call that throws never gets here.
    /// </summary>
    internal void Completed(ManagedThread me, Step step)
    {
        if (step.Completes is not { } op)
        {
            return;
        }

        lock (_sync)
        {
            Guard(() => _model.Complete(me, op));
        }
    }

    /// <summary>
    /// Records an operation that isn't a scheduling point, after its real call returned: a lock exit, a
    /// release, a set or reset. While the run is aborting the model is still updated, but nothing is logged.
    /// </summary>
    internal void Note(ManagedThread me, Func<SchedulerModel, LogEvent> change)
    {
        lock (_sync)
        {
            if (_aborting)
            {
                try
                {
                    change(_model);
                }
                catch (InvalidOperationException)
                {
                    // Unwinding can exit things in an order the model doesn't expect; nothing is logged anyway.
                }

                return;
            }

            Guard(() => Record(change(_model)));
        }
    }

    /// <summary>The virtual clock, in milliseconds since the run began.</summary>
    internal long Now
    {
        get
        {
            lock (_sync)
            {
                return _model.Now;
            }
        }
    }

    internal void Pulse(ManagedThread me, object obj, bool all, string site)
    {
        lock (_sync)
        {
            ThrowIfAborting();
            try
            {
                Record(all ? _model.PulseAll(me, obj, site) : _model.Pulse(me, obj, _strategy, site));
            }
            catch (ReplayDivergedException e)
            {
                Fail(ToolError(e.Message));
                throw new RunAbortedException();
            }
        }
    }

    /// <summary>
    /// <c>Monitor.Wait</c>, done without the real one: exit the real monitor as many times as it was
    /// entered, wait for the turn like at any scheduling point, then enter it again as many times.
    /// To the program this looks the same, and the controller never has to take a program's lock.
    /// </summary>
    internal bool Wait(ManagedThread me, object obj, int timeout, string site)
    {
        int count;
        lock (_sync)
        {
            ThrowIfAborting();
            count = _model.MonitorOf(obj).Owner == me ? _model.MonitorOf(obj).Count : 0;
        }

        for (var i = 0; i < count; i++)
        {
            Monitor.Exit(obj);
        }

        if (Monitor.IsEntered(obj))
        {
            Fail(ToolError($"{me} waits on {obj.GetType().FullName} at {site}, but entered it in code the race finder did not see"));
            throw new RunAbortedException();
        }

        Step step;
        lock (_sync)
        {
            ThrowIfAborting();
            Guard(() => Record(_model.Wait(me, obj, timeout, site)));
            step = HandOff(me);
        }

        for (var i = 0; i < count; i++)
        {
            Monitor.Enter(obj);
        }

        return step.Result;
    }

    /// <summary>Records a tool error: the race finder lost control, it is not a bug in the program.</summary>
    internal void ToolFailure(string message) => Fail(ToolError(message));

    /// <summary>Records the first failure or tool error; the controller ends the run at its next turn.</summary>
    internal void Fail(Outcome outcome)
    {
        lock (_sync)
        {
            _failure ??= outcome;
            Monitor.PulseAll(_sync);
        }
    }

    internal static Thread NewRealThread(Slot slot, Action body) =>
        new(() => RunBody(slot, body)) { IsBackground = true };

    /// <summary>Runs <paramref name="body"/> on a managed thread, or plainly outside a run.</summary>
    internal static void RunBody(Slot slot, Action body)
    {
        var me = slot.Managed;
        if (me?.Run is { } run)
        {
            run.ThreadMain(me, body, slot);
        }
        else
        {
            body();
        }
    }

    private void Record(LogEvent e)
    {
        if (_aborting)
        {
            return;
        }

        _events.Add(e);
        try
        {
            _strategy.Recorded(e);
        }
        catch (ReplayDivergedException ex)
        {
            _failure ??= ToolError(ex.Message);
        }
    }

    /// <summary>A model rule broken by a hook call is a bug in the tool, not in the program.</summary>
    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException e)
        {
            _failure ??= ToolError(e.Message);
            throw new RunAbortedException();
        }
    }

    private void ThrowIfAborting()
    {
        if (_aborting)
        {
            throw new RunAbortedException();
        }
    }

    private string LastEvent() =>
        _events.Count == 0 ? "the start of the run" : $"event #{_events.Count}: {LogWriter.FormatEvent(_events.Count, _events[^1])}";

    private static string Describe(Outcome outcome) => LogText.FormatOutcome(outcome);

    private static Outcome ToolError(string message) => new(OutcomeKind.ToolError, Message: message);
}

/// <summary>
/// Connects a <see cref="Thread"/> made by <see cref="Hooks.NewThread(ThreadStart, string)"/> with
/// the managed thread it becomes when it is started during a run.
/// </summary>
internal sealed class Slot
{
    public ManagedThread? Managed { get; set; }

    /// <summary>What the thread pauses at first, in place of BEGIN.</summary>
    public Operation? First { get; set; }

    /// <summary>The step granted for that first pause.</summary>
    public Step? FirstStep { get; set; }

    /// <summary>The thread runs a queued task, so its body isn't wrapped in a task of its own.</summary>
    public bool IsTask { get; init; }
}
