using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

/// <summary>Deadlines on the virtual clock: when a timed operation may time out, and how the clock moves.</summary>
public class VirtualClockTests
{
    private readonly SchedulerModel _model = new();
    private readonly object _a = new();
    private readonly ManagedThread _t0;
    private readonly ManagedThread _t1;
    private readonly ManagedThread _t2;

    public VirtualClockTests()
    {
        _t0 = _model.AddThread();
        _t1 = _model.AddThread();
        _t2 = _model.AddThread();
    }

    private static Operation Sleep(int ms) => Operation.Sleep(ms, "S:1");

    private Step Pick(ManagedThread thread)
    {
        var enabled = _model.Enabled();
        Assert.Contains(thread, enabled);
        return _model.Apply(thread, enabled.Count);
    }

    private void Enter(ManagedThread thread, object obj)
    {
        _model.Pause(thread, Operation.Enter(_model.MonitorOf(obj), "S:2"));
        Pick(thread);
    }

    [Fact]
    public void The_clock_starts_at_zero()
    {
        Assert.Equal(0, _model.Now);
        Assert.Null(_model.EarliestDeadline);
    }

    [Fact]
    public void Deadlines_fire_in_order()
    {
        _model.Pause(_t0, Sleep(100));
        _model.Pause(_t1, Sleep(50));

        Assert.Equal([_t1], _model.Enabled());
        var first = Pick(_t1);
        Assert.Equal(50, _model.Now);
        Assert.Equal(new Choice(Of: 1, Clock: 50), first.Event.Choice);

        var second = Pick(_t0);
        Assert.Equal(100, _model.Now);
        Assert.Equal(new Choice(Of: 1, Clock: 100), second.Event.Choice);
    }

    [Fact]
    public void Equal_deadlines_can_fire_in_either_order()
    {
        _model.Pause(_t0, Sleep(50));
        _model.Pause(_t1, Sleep(50));

        Assert.Equal([_t0, _t1], _model.Enabled());
        Pick(_t1);
        var second = Pick(_t0);

        Assert.Equal(50, _model.Now);
        Assert.Null(second.Event.Choice.Clock);
    }

    [Fact]
    public void A_timeout_can_still_win_over_work_that_is_ready()
    {
        _model.Pause(_t0, Operation.Begin());
        _model.Pause(_t1, Sleep(10));

        Assert.Equal([_t0, _t1], _model.Enabled());
    }

    [Fact]
    public void A_deadline_counts_from_when_the_thread_paused()
    {
        _model.Pause(_t0, Sleep(50));
        Pick(_t0);
        _model.Pause(_t0, Sleep(30));

        Assert.Equal(80, _t0.Deadline);
        Assert.Equal(80, _model.EarliestDeadline);
    }

    [Fact]
    public void A_sleep_of_zero_is_a_plain_scheduling_point()
    {
        _model.Pause(_t0, Operation.Begin());
        _model.Pause(_t1, Sleep(0));

        Assert.Equal([_t0, _t1], _model.Enabled());
        var step = Pick(_t1);

        Assert.Equal(0, _model.Now);
        Assert.Equal("0ms", step.Event.Target);
        Assert.Equal(new Choice(Of: 2), step.Event.Choice);
    }

    [Fact]
    public void An_infinite_sleep_never_ends()
    {
        _model.Pause(_t0, Sleep(Timeout.Infinite));

        Assert.Empty(_model.Enabled());
        Assert.Contains("T0 sleeps forever at S:1", _model.DescribeBlocked());
    }

    [Fact]
    public void Work_that_is_ready_doesnt_move_the_clock()
    {
        _model.Pause(_t1, Operation.Begin());
        Pick(_t1);
        _model.End(_t1);
        _model.Pause(_t0, Operation.Join(_t1, 100, "S:3"));

        var join = Pick(_t0);

        Assert.True(join.Result);
        Assert.Equal(0, _model.Now);
        Assert.Null(join.Event.Choice.Clock);
    }

    [Fact]
    public void A_timed_try_enter_waits_for_the_monitor_until_its_deadline()
    {
        Enter(_t0, _a);
        _model.Pause(_t1, Operation.TryEnter(_model.MonitorOf(_a), "S:4", timeout: 100));
        _model.Pause(_t2, Sleep(50));

        Assert.Equal([_t2], _model.Enabled());
        Pick(_t2);

        var tryEnter = Pick(_t1);
        Assert.False(tryEnter.Result);
        Assert.Equal(new Choice(Of: 1, Busy: true, Clock: 100), tryEnter.Event.Choice);
    }

    [Fact]
    public void A_timed_try_enter_gets_the_monitor_once_it_is_free()
    {
        Enter(_t0, _a);
        _model.Pause(_t1, Operation.TryEnter(_model.MonitorOf(_a), "S:4", timeout: 100));
        _model.Exit(_t0, _a, "S:5");

        var tryEnter = Pick(_t1);

        Assert.True(tryEnter.Result);
        Assert.Equal(0, _model.Now);
        Assert.Same(_t1, _model.MonitorOf(_a).Owner);
    }

    [Fact]
    public void A_wait_whose_monitor_is_held_doesnt_hold_back_later_deadlines()
    {
        // T1 waits with a 50 ms timeout; T0 then takes the monitor and sleeps 100 ms holding it.
        Enter(_t1, _a);
        _model.Wait(_t1, _a, 50, "S:6");
        Enter(_t0, _a);
        _model.Pause(_t0, Sleep(100));

        Assert.Equal(100, _model.EarliestDeadline);
        Assert.Equal([_t0], _model.Enabled());
        Pick(_t0);
        _model.Exit(_t0, _a, "S:7");

        // T1's deadline has passed: it times out now, and the clock doesn't go back.
        var wake = Pick(_t1);
        Assert.False(wake.Result);
        Assert.Equal(new Choice(Of: 1, Timeout: true), wake.Event.Choice);
        Assert.Equal(100, _model.Now);
    }

    [Fact]
    public void Ended_threads_have_no_deadline()
    {
        _model.Pause(_t0, Sleep(10));
        _model.End(_t0);

        Assert.Null(_t0.Deadline);
        Assert.Null(_model.EarliestDeadline);
    }

    [Fact]
    public void Semaphore_reader_writer_and_event_waits_time_out_in_deadline_order()
    {
        var semaphore = _model.SemaphoreOf(new object(), 0);
        var ev = _model.EventOf(new object(), isSet: false);
        _model.Pause(_t0, Operation.SemaphoreWait(semaphore, 30, "S:8"));
        _model.Pause(_t1, Operation.EventWait(ev, 20, "S:9"));

        Assert.Equal([_t1], _model.Enabled());
        Assert.Equal(new Choice(Of: 1, Timeout: true, Clock: 20), Pick(_t1).Event.Choice);
        Assert.Equal(new Choice(Of: 1, Timeout: true, Clock: 30), Pick(_t0).Event.Choice);
    }

    [Fact]
    public void A_negative_timeout_other_than_infinite_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Operation.Sleep(-2, "S:1"));
    }
}
