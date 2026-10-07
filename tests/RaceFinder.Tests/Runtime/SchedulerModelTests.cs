using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

public class SchedulerModelTests
{
    private readonly SchedulerModel _model = new();
    private readonly object _a = new();
    private readonly object _b = new();

    private Step Run(ManagedThread thread, Operation op)
    {
        _model.Pause(thread, op);
        Assert.Contains(thread, _model.Enabled());
        return _model.Apply(thread, _model.Enabled().Count);
    }

    private void Enter(ManagedThread thread, object obj) => Run(thread, Operation.Enter(_model.MonitorOf(obj), "S:1"));

    private sealed class PickLast : IStrategy
    {
        public ManagedThread PickThread(IReadOnlyList<ManagedThread> enabled) => enabled[^1];

        public ManagedThread PickWaiter(IReadOnlyList<ManagedThread> waiters) => waiters[^1];

        public bool PickInline(ManagedThread current) => false;
    }

    [Fact]
    public void Threads_get_ids_in_start_order()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();

        Assert.Equal([0, 1], _model.Threads.Select(t => t.Id));
        Assert.Equal("T1", t1.Name);
        Assert.False(t0.IsPaused);
    }

    [Fact]
    public void Objects_get_ids_in_first_use_order_by_reference()
    {
        Assert.Equal(0, _model.ObjectId(_b));
        Assert.Equal(1, _model.ObjectId(_a));
        Assert.Equal(0, _model.ObjectId(_b));
        Assert.Equal(2, _model.ObjectId("x" + Random.Shared.Next(1)));
        Assert.Same(_model.MonitorOf(_a), _model.MonitorOf(_a));
        Assert.Equal("@1", _model.MonitorOf(_a).Name);
    }

    [Fact]
    public void Enabled_threads_are_sorted_by_id()
    {
        var threads = Enumerable.Range(0, 4).Select(_ => _model.AddThread()).ToList();
        _model.Pause(threads[3], Operation.Begin());
        _model.Pause(threads[1], Operation.Begin());
        _model.Pause(threads[2], Operation.Begin());

        Assert.Equal([1, 2, 3], _model.Enabled().Select(t => t.Id));
    }

    [Fact]
    public void Apply_logs_the_decision_and_clears_the_pending_operation()
    {
        var t0 = _model.AddThread();
        _model.Pause(t0, Operation.VolatileRead("P._x", 4, "P.Run:3"));

        var step = _model.Apply(t0, 2);

        Assert.Equal(new LogEvent(0, EventKind.VRead, "P._x @4", "P.Run:3", Choice.Picked(2)), step.Event);
        Assert.True(step.Result);
        Assert.False(t0.IsPaused);
    }

    [Fact]
    public void Start_gives_the_child_the_next_id()
    {
        var t0 = _model.AddThread();

        var step = Run(t0, Operation.Start("P.Run:5"));

        Assert.Equal(1, step.Started!.Id);
        Assert.Equal("T1", step.Event.Target);
        Assert.Equal(2, _model.Threads.Count);
    }

    [Fact]
    public void A_thread_cannot_pause_twice_or_after_it_ended()
    {
        var t0 = _model.AddThread();
        _model.Pause(t0, Operation.Begin());

        Assert.Throws<InvalidOperationException>(() => _model.Pause(t0, Operation.Begin()));
        _model.End(t0);
        Assert.Throws<InvalidOperationException>(() => _model.Pause(t0, Operation.Begin()));
    }

    [Fact]
    public void A_thread_that_is_not_enabled_cannot_be_applied()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        Enter(t0, _a);
        _model.Pause(t1, Operation.Enter(_model.MonitorOf(_a), "S:2"));

        Assert.Throws<InvalidOperationException>(() => _model.Apply(t1, 1));
    }

    [Fact]
    public void Monitors_are_reentrant()
    {
        var t0 = _model.AddThread();
        var m = _model.MonitorOf(_a);

        Enter(t0, _a);
        Enter(t0, _a);
        Assert.Equal(2, m.Count);

        _model.Exit(t0, _a, "S:3");
        Assert.Same(t0, m.Owner);
        _model.Exit(t0, _a, "S:3");
        Assert.True(m.IsFree);
    }

    [Fact]
    public void Enter_waits_until_the_owner_has_exited()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        Enter(t0, _a);
        _model.Pause(t1, Operation.Enter(_model.MonitorOf(_a), "S:2"));

        Assert.DoesNotContain(t1, _model.Enabled());

        var exit = _model.Exit(t0, _a, "S:3");

        Assert.Equal(new LogEvent(0, EventKind.MExit, "@0", "S:3", new Choice()), exit);
        Assert.Contains(t1, _model.Enabled());
    }

    [Fact]
    public void Exit_by_a_thread_that_does_not_own_the_monitor_is_a_tool_bug()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        Enter(t0, _a);

        Assert.Throws<InvalidOperationException>(() => _model.Exit(t1, _a, "S:1"));
        Assert.Throws<InvalidOperationException>(() => _model.Exit(t0, _b, "S:1"));
    }

    [Fact]
    public void TryEnter_is_always_enabled_and_reports_busy_when_owned()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        Enter(t0, _a);

        var busy = Run(t1, Operation.TryEnter(_model.MonitorOf(_a), "S:4"));

        Assert.False(busy.Result);
        Assert.Equal(new Choice(Of: 1, Busy: true), busy.Event.Choice);
        Assert.Same(t0, _model.MonitorOf(_a).Owner);

        _model.Exit(t0, _a, "S:5");
        var got = Run(t1, Operation.TryEnter(_model.MonitorOf(_a), "S:4"));

        Assert.True(got.Result);
        Assert.Equal(Choice.Picked(1), got.Event.Choice);
        Assert.Same(t1, _model.MonitorOf(_a).Owner);
    }

    [Fact]
    public void Wait_releases_the_whole_count_and_wake_restores_it()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        var m = _model.MonitorOf(_a);
        Enter(t0, _a);
        Enter(t0, _a);

        var wait = _model.Wait(t0, _a, Timeout.Infinite, "S:6");

        Assert.Equal(new LogEvent(0, EventKind.Wait, "@0", "S:6", new Choice()), wait);
        Assert.True(m.IsFree);
        Assert.Equal(EventKind.Wake, t0.Pending!.Kind);
        Assert.Equal([t0], m.Waiting);

        Enter(t1, _a);
        _model.Pulse(t1, _a, new PickLast(), "S:7");
        Assert.DoesNotContain(t0, _model.Enabled());
        _model.Exit(t1, _a, "S:8");

        var wake = _model.Apply(t0, _model.Enabled().Count);

        Assert.True(wake.Result);
        Assert.Equal(new LogEvent(0, EventKind.Wake, "@0", "S:6", Choice.Picked(1)), wake.Event);
        Assert.Same(t0, m.Owner);
        Assert.Equal(2, m.Count);
        Assert.Empty(m.Waiting);
    }

    [Fact]
    public void An_untimed_wait_is_never_enabled_until_pulsed()
    {
        var t0 = _model.AddThread();
        Enter(t0, _a);

        _model.Wait(t0, _a, Timeout.Infinite, "S:6");

        Assert.Empty(_model.Enabled());
        Assert.Contains("was never pulsed", Assert.Single(_model.DescribeBlocked()));
    }

    [Fact]
    public void A_timed_wait_can_time_out_once_the_monitor_is_free()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        Enter(t0, _a);
        _model.Wait(t0, _a, 0, "S:6");
        Enter(t1, _a);

        Assert.DoesNotContain(t0, _model.Enabled());

        _model.Exit(t1, _a, "S:7");
        var wake = _model.Apply(t0, 1);

        Assert.False(wake.Result);
        Assert.Equal(new Choice(Of: 1, Timeout: true), wake.Event.Choice);
        Assert.Same(t0, _model.MonitorOf(_a).Owner);
    }

    [Fact]
    public void Pulse_moves_one_waiter_and_logs_the_choice_only_when_there_were_several()
    {
        var waiters = Enumerable.Range(0, 3).Select(_ => _model.AddThread()).ToList();
        var pulser = _model.AddThread();
        foreach (var w in waiters)
        {
            Enter(w, _a);
            _model.Wait(w, _a, Timeout.Infinite, "S:1");
        }

        Enter(pulser, _a);
        var first = _model.Pulse(pulser, _a, new PickLast(), "S:2");
        var second = _model.Pulse(pulser, _a, new PickLast(), "S:2");
        var third = _model.Pulse(pulser, _a, new PickLast(), "S:2");
        var none = _model.Pulse(pulser, _a, new PickLast(), "S:2");

        Assert.Equal(new Choice(Wakes: 2), first.Choice);
        Assert.Equal(new Choice(Wakes: 1), second.Choice);
        Assert.Equal(new Choice(), third.Choice);
        Assert.Equal(new LogEvent(3, EventKind.Pulse, "@0", "S:2", new Choice()), none);
        Assert.All(waiters, w => Assert.True(_model.MonitorOf(_a).IsPulsed(w)));
    }

    [Fact]
    public void PulseAll_moves_every_waiter()
    {
        var waiters = Enumerable.Range(0, 3).Select(_ => _model.AddThread()).ToList();
        var pulser = _model.AddThread();
        foreach (var w in waiters)
        {
            Enter(w, _a);
            _model.Wait(w, _a, Timeout.Infinite, "S:1");
        }

        Enter(pulser, _a);
        var e = _model.PulseAll(pulser, _a, "S:3");
        _model.Exit(pulser, _a, "S:4");

        Assert.Equal(new LogEvent(3, EventKind.PulseAll, "@0", "S:3", new Choice()), e);
        Assert.Equal(waiters, _model.Enabled());
    }

    [Fact]
    public void Wait_and_pulse_need_the_monitor()
    {
        var t0 = _model.AddThread();

        Assert.Throws<InvalidOperationException>(() => _model.Wait(t0, _a, Timeout.Infinite, "S:1"));
        Assert.Throws<InvalidOperationException>(() => _model.Pulse(t0, _a, new PickLast(), "S:1"));
        Assert.Throws<InvalidOperationException>(() => _model.PulseAll(t0, _a, "S:1"));
    }

    [Fact]
    public void Join_waits_for_the_thread_to_end()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        _model.Pause(t0, Operation.Join(t1, Timeout.Infinite, "S:9"));

        Assert.Empty(_model.Enabled());

        var end = _model.End(t1);
        var join = _model.Apply(t0, 1);

        Assert.Equal(new LogEvent(1, EventKind.End, "", "", new Choice()), end);
        Assert.True(join.Result);
        Assert.Equal(new LogEvent(0, EventKind.Join, "T1", "S:9", Choice.Picked(1)), join.Event);
    }

    [Fact]
    public void A_join_with_no_time_left_times_out_if_the_thread_is_running()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();

        var join = Run(t0, Operation.Join(t1, 0, "S:9"));

        Assert.False(join.Result);
        Assert.Equal(new Choice(Of: 1, Timeout: true), join.Event.Choice);
    }

    [Fact]
    public void Begin_start_and_field_accesses_are_always_enabled()
    {
        var t0 = _model.AddThread();
        var ops = new[]
        {
            Operation.Begin(),
            Operation.Start("S:1"),
            Operation.VolatileRead("P._x", null, "S:2"),
            Operation.VolatileWrite("P._x", 0, "S:3"),
            Operation.Atomic("P._n", "S:4"),
        };

        foreach (var op in ops)
        {
            Run(t0, op);
        }
    }

    [Fact]
    public void All_ended_is_true_only_when_every_thread_has_ended()
    {
        var t0 = _model.AddThread();
        var t1 = _model.AddThread();
        _model.End(t1);

        Assert.False(_model.AllEnded);
        _model.End(t0);
        Assert.True(_model.AllEnded);
    }

    [Fact]
    public void A_lock_order_deadlock_is_described_thread_by_thread()
    {
        var t1 = _model.AddThread();
        var t2 = _model.AddThread();
        Enter(t1, _a);
        Enter(t2, _b);
        _model.Pause(t1, Operation.Enter(_model.MonitorOf(_b), "P.Left:10"));
        _model.Pause(t2, Operation.Enter(_model.MonitorOf(_a), "P.Right:20"));

        Assert.Empty(_model.Enabled());
        Assert.Equal(
            ["T0 wants to enter @1, owned by T1 at P.Left:10", "T1 wants to enter @0, owned by T0 at P.Right:20"],
            _model.DescribeBlocked());
    }
}
