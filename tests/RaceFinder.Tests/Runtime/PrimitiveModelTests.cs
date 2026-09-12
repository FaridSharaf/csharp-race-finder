using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

/// <summary>The model of <c>Lock</c>, <c>SemaphoreSlim</c>, <c>ReaderWriterLockSlim</c> and <c>ManualResetEventSlim</c>.</summary>
public class PrimitiveModelTests
{
    private readonly SchedulerModel _model = new();
    private readonly object _obj = new();
    private readonly ManagedThread _t0;
    private readonly ManagedThread _t1;
    private readonly ManagedThread _t2;

    public PrimitiveModelTests()
    {
        _t0 = _model.AddThread();
        _t1 = _model.AddThread();
        _t2 = _model.AddThread();
    }

    private bool EnabledAt(ManagedThread thread, Operation op)
    {
        _model.Pause(thread, op);
        return _model.IsEnabled(thread);
    }

    /// <summary>Pauses, applies and completes, as the runtime will: the model changes only in <c>Complete</c>.</summary>
    private Step Go(ManagedThread thread, Operation op)
    {
        _model.Pause(thread, op);
        Assert.True(_model.IsEnabled(thread), $"{thread} should be enabled at {op.Kind}");
        var step = _model.Apply(thread, 1);
        if (step.Completes is { } done)
        {
            _model.Complete(thread, done);
        }

        return step;
    }

    /// <summary>Applies and completes the operation the thread is already paused at.</summary>
    private void Finish(ManagedThread thread)
    {
        Assert.True(_model.IsEnabled(thread));
        if (_model.Apply(thread, 1).Completes is { } done)
        {
            _model.Complete(thread, done);
        }
    }

    private RwLockState RwState => _model.RwLockOf(_obj);

    private Operation Rw(RwMode mode, int timeout = Timeout.Infinite) => Operation.RwEnter(RwState, mode, timeout, "S:1");

    [Fact]
    public void A_lock_is_owned_and_reentrant_like_a_monitor()
    {
        var lockState = _model.LockOf(_obj);

        Go(_t0, Operation.LockEnter(lockState, "S:1"));
        Go(_t0, Operation.LockEnter(lockState, "S:2"));

        Assert.Equal(_t0, lockState.Owner);
        Assert.Equal(2, lockState.Count);
        Assert.False(EnabledAt(_t1, Operation.LockEnter(lockState, "S:3")));

        Assert.Equal(EventKind.LExit, _model.LockExit(_t0, _obj, "S:4").Kind);
        _model.LockExit(_t0, _obj, "S:5");
        Assert.True(_model.IsEnabled(_t1));
    }

    [Fact]
    public void A_lock_has_its_own_state_apart_from_the_objects_monitor()
    {
        Go(_t0, Operation.LockEnter(_model.LockOf(_obj), "S:1"));

        Assert.True(_model.MonitorOf(_obj).IsFree);
        Assert.Equal(_model.LockOf(_obj).Id, _model.MonitorOf(_obj).Id);
    }

    [Fact]
    public void A_lock_try_enter_is_always_enabled_and_busy_when_owned()
    {
        var lockState = _model.LockOf(_obj);
        Go(_t0, Operation.LockEnter(lockState, "S:1"));

        var step = Go(_t1, Operation.LockTry(lockState, "S:2"));

        Assert.False(step.Result);
        Assert.True(step.Event.Choice.Busy);
        Assert.Null(step.Completes);
        Assert.Equal(_t0, lockState.Owner);
    }

    [Fact]
    public void Nothing_changes_until_the_real_call_returns()
    {
        var lockState = _model.LockOf(_obj);
        _model.Pause(_t0, Operation.LockEnter(lockState, "S:1"));

        var step = _model.Apply(_t0, 1);

        Assert.True(lockState.IsFree);
        Assert.NotNull(step.Completes);
        _model.Complete(_t0, step.Completes);
        Assert.Equal(_t0, lockState.Owner);
    }

    [Fact]
    public void A_semaphore_lets_threads_through_while_it_has_permits()
    {
        var semaphore = _model.SemaphoreOf(_obj, currentCount: 1);

        Go(_t0, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:1"));

        Assert.Equal(0, semaphore.Count);
        Assert.False(EnabledAt(_t1, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:2")));
        Assert.Equal("@0", _model.SemaphoreRelease(_t0, _obj, 0, 1, "S:3").Target);
        Assert.True(_model.IsEnabled(_t1));
    }

    [Fact]
    public void The_count_is_read_only_the_first_time()
    {
        Assert.Equal(2, _model.SemaphoreOf(_obj, 2).Count);
        Assert.Equal(2, _model.SemaphoreOf(_obj, 9).Count);
        Assert.False(_model.EventOf(new object(), isSet: false).IsSet);
    }

    [Fact]
    public void A_timed_semaphore_wait_with_no_permits_times_out()
    {
        var semaphore = _model.SemaphoreOf(_obj, 0);

        var step = Go(_t0, Operation.SemaphoreWait(semaphore, 0, "S:1"));

        Assert.False(step.Result);
        Assert.True(step.Event.Choice.Timeout);
        Assert.Equal(0, semaphore.Count);
    }

    [Fact]
    public void Semaphore_permits_are_counted_per_thread()
    {
        var semaphore = _model.SemaphoreOf(_obj, 3);
        Go(_t0, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:1"));
        Go(_t1, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:1"));
        Go(_t1, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:1"));

        Assert.Equal([_t0, _t1], semaphore.Holders);
        Assert.Equal(2, semaphore.PermitsOf(_t1));

        // T2 never waited: its release comes off the other holders, in id order.
        var release = _model.SemaphoreRelease(_t2, _obj, 0, 2, "S:2");

        Assert.Equal("@0 +2", release.Target);
        Assert.Equal(2, semaphore.Count);
        Assert.Equal([_t1], semaphore.Holders);
        Assert.Equal(1, semaphore.PermitsOf(_t1));
    }

    [Fact]
    public void Readers_share_and_a_writer_is_alone()
    {
        Go(_t0, Rw(RwMode.Read));
        Go(_t1, Rw(RwMode.Read));

        Assert.Equal([_t0, _t1], RwState.Readers);
        Assert.False(EnabledAt(_t2, Rw(RwMode.Write)));

        _model.RwExit(_t0, _obj, RwMode.Read, "S:2");
        Assert.False(_model.IsEnabled(_t2));
        Assert.Equal(EventKind.RExit, _model.RwExit(_t1, _obj, RwMode.Read, "S:2").Kind);
        Assert.True(_model.IsEnabled(_t2));
    }

    [Fact]
    public void A_blocked_writer_holds_back_new_readers_but_not_reentering_ones()
    {
        Go(_t0, Rw(RwMode.Read));
        Assert.False(EnabledAt(_t1, Rw(RwMode.Write)));

        Assert.False(EnabledAt(_t2, Rw(RwMode.Read)));
        Assert.False(EnabledAt(_model.AddThread(), Rw(RwMode.Upgradeable)));
        Assert.Contains("T1 wants write mode of @0, read by T0 at S:1", _model.DescribeBlocked());
        Assert.Contains("T2 wants read mode of @0, behind a writer that is waiting for it at S:1", _model.DescribeBlocked());

        // T0 already reads, so it may enter again; the real lock decides whether recursion is allowed.
        _model.Pause(_t0, Rw(RwMode.Read));
        Assert.True(_model.IsEnabled(_t0));
    }

    [Fact]
    public void A_writer_that_could_go_ahead_holds_back_nobody()
    {
        Assert.True(EnabledAt(_t1, Rw(RwMode.Write)));

        Assert.True(EnabledAt(_t2, Rw(RwMode.Read)));
    }

    [Fact]
    public void One_upgradeable_reader_at_a_time_and_it_can_upgrade_alone()
    {
        Go(_t0, Rw(RwMode.Upgradeable));

        Assert.False(EnabledAt(_t1, Rw(RwMode.Upgradeable)));
        Go(_t2, Rw(RwMode.Read));

        Assert.False(EnabledAt(_t0, Rw(RwMode.Write)));
        Assert.Contains("T0 wants write mode of @0, read by T2 at S:1", _model.DescribeBlocked());
        _model.RwExit(_t2, _obj, RwMode.Read, "S:2");
        Finish(_t0);

        Assert.Equal(_t0, RwState.Writer);
        Assert.Equal(_t0, RwState.Upgradeable);
    }

    [Fact]
    public void A_writer_may_enter_any_mode_again()
    {
        Go(_t0, Rw(RwMode.Write));

        Assert.True(EnabledAt(_t0, Rw(RwMode.Read)));
        Assert.False(EnabledAt(_t1, Rw(RwMode.Read)));
    }

    [Fact]
    public void A_reader_trying_to_write_is_let_through_so_the_real_lock_can_throw()
    {
        Go(_t0, Rw(RwMode.Read));

        Assert.True(EnabledAt(_t0, Rw(RwMode.Write)));
    }

    [Fact]
    public void Exits_count_down_reentrant_entries()
    {
        Go(_t0, Rw(RwMode.Write));
        Go(_t0, Rw(RwMode.Write));

        _model.RwExit(_t0, _obj, RwMode.Write, "S:2");
        Assert.Equal(_t0, RwState.Writer);
        Assert.Equal(EventKind.WExit, _model.RwExit(_t0, _obj, RwMode.Write, "S:2").Kind);
        Assert.Null(RwState.Writer);
        Assert.Throws<InvalidOperationException>(() => _model.RwExit(_t0, _obj, RwMode.Write, "S:2"));
    }

    [Fact]
    public void A_timed_enter_that_cannot_get_in_times_out()
    {
        Go(_t0, Rw(RwMode.Write));

        var step = Go(_t1, Rw(RwMode.Read, timeout: 0));

        Assert.False(step.Result);
        Assert.Equal(EventKind.REnter, step.Event.Kind);
        Assert.True(step.Event.Choice.Timeout);
        Assert.Empty(RwState.Readers);
    }

    [Fact]
    public void An_event_lets_waiters_through_only_while_set()
    {
        var ev = _model.EventOf(_obj, isSet: false);

        Assert.False(EnabledAt(_t0, Operation.EventWait(ev, Timeout.Infinite, "S:1")));
        Assert.Equal(EventKind.ESet, _model.EventSet(_t1, _obj, false, "S:2").Kind);
        Assert.True(_model.IsEnabled(_t0));
        Assert.Equal(EventKind.EReset, _model.EventReset(_t1, _obj, true, "S:3").Kind);
        Assert.False(_model.IsEnabled(_t0));
        Assert.Contains("T0 waits on @0, which is not set at S:1", _model.DescribeBlocked());
    }

    [Fact]
    public void Blocked_threads_are_described()
    {
        Go(_t0, Operation.LockEnter(_model.LockOf(_obj), "S:1"));
        _model.Pause(_t1, Operation.LockEnter(_model.LockOf(_obj), "S:2"));
        var semaphore = new object();
        _model.Pause(_t2, Operation.SemaphoreWait(_model.SemaphoreOf(semaphore, 0), Timeout.Infinite, "S:3"));

        Assert.Equal(
            ["T0 is running", "T1 wants to enter @0, owned by T0 at S:2", "T2 waits on @1, which has no permits left at S:3"],
            _model.DescribeBlocked());
    }
}
