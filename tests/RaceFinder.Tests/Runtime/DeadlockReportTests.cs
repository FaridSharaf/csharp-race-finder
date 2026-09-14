using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

/// <summary>The wait-for graph behind a deadlock report, and the cycle it names.</summary>
public class DeadlockReportTests
{
    private readonly SchedulerModel _model = new();
    private readonly List<ManagedThread> _t = [];
    private readonly object _a = new();
    private readonly object _b = new();
    private readonly object _c = new();

    public DeadlockReportTests()
    {
        for (var i = 0; i < 4; i++)
        {
            _t.Add(_model.AddThread());
        }
    }

    /// <summary>Pauses at the operation, then lets it happen and completes it, as the runtime does.</summary>
    private void Do(int thread, Operation op)
    {
        _model.Pause(_t[thread], op);
        Assert.True(_model.IsEnabled(_t[thread]), $"T{thread} should be able to do {op.Kind}");
        if (_model.Apply(_t[thread], 1).Completes is { } done)
        {
            _model.Complete(_t[thread], done);
        }
    }

    private void Block(int thread, Operation op)
    {
        _model.Pause(_t[thread], op);
        Assert.False(_model.IsEnabled(_t[thread]), $"T{thread} should be blocked at {op.Kind}");
    }

    private Operation Monitor(object obj, string site) => Operation.Enter(_model.MonitorOf(obj), site);

    private Operation Lock(object obj, string site) => Operation.LockEnter(_model.LockOf(obj), site);

    private Operation Semaphore(object obj, string site) => Operation.SemaphoreWait(_model.SemaphoreOf(obj, 1), Timeout.Infinite, site);

    private Operation Rw(object obj, RwMode mode, string site) => Operation.RwEnter(_model.RwLockOf(obj), mode, Timeout.Infinite, site);

    private void EndUnused()
    {
        foreach (var thread in _t.Where(t => t.Pending is null && !t.Ended))
        {
            _model.End(thread);
        }
    }

    [Fact]
    public void Two_monitors_taken_in_opposite_orders()
    {
        Do(1, Monitor(_a, "A:1"));
        Do(2, Monitor(_b, "B:1"));
        Block(1, Monitor(_b, "A:2"));
        Block(2, Monitor(_a, "B:2"));
        Block(0, Operation.Join(_t[1], Timeout.Infinite, "Main:1"));
        EndUnused();

        var report = _model.Deadlock();

        Assert.Equal(
            "lock cycle: T1 -> T2 -> T1\n" +
            "  T1 holds @0 (since A:1) and wants @1 at A:2\n" +
            "  T2 holds @1 (since B:1) and wants @0 at B:2\n" +
            "also blocked:\n" +
            "  T0 joins T1, which has not ended at Main:1",
            report.ToString());
        Assert.Equal([1], report.Blocked.Single(b => b.Thread == 0).WaitsFor);
    }

    [Fact]
    public void A_cycle_across_a_lock_and_a_semaphore()
    {
        Do(1, Lock(_a, "L:1"));
        Do(2, Semaphore(_b, "S:1"));
        Block(1, Semaphore(_b, "L:2"));
        Block(2, Lock(_a, "S:2"));
        EndUnused();

        var report = _model.Deadlock();

        Assert.Equal(
            "lock cycle: T1 -> T2 -> T1\n" +
            "  T1 holds @0 (since L:1) and waits on @1 at L:2\n" +
            "  T2 holds @1 (since S:1) and wants @0 at S:2",
            report.ToString());
    }

    [Fact]
    public void A_cycle_through_a_write_lock_and_its_reader()
    {
        Do(1, Rw(_a, RwMode.Read, "R:1"));
        Do(2, Monitor(_b, "M:1"));
        Block(1, Monitor(_b, "R:2"));
        Block(2, Rw(_a, RwMode.Write, "M:2"));
        EndUnused();

        var report = _model.Deadlock();

        Assert.Equal([1, 2], report.Cycle.Select(c => c.Thread));
        Assert.Equal("T1 holds @0 (since R:1) and wants @1 at R:2", report.Cycle[0].ToString());
        Assert.Equal("T2 holds @1 (since M:1) and wants write mode of @0 at M:2", report.Cycle[1].ToString());
    }

    [Fact]
    public void A_reader_held_back_by_a_waiting_writer_waits_for_that_writer()
    {
        Do(1, Rw(_a, RwMode.Read, "R:1"));
        Block(2, Rw(_a, RwMode.Write, "W:1"));
        Do(1, Monitor(_b, "R:2"));
        Block(3, Rw(_a, RwMode.Read, "R3:1"));

        var report = _model.Deadlock();

        Assert.Equal([2], report.Blocked.Single(b => b.Thread == 3).WaitsFor);
        Assert.Equal([1], report.Blocked.Single(b => b.Thread == 2).WaitsFor);
    }

    [Fact]
    public void A_join_in_the_cycle_holds_nothing()
    {
        // T1 holds the monitor and joins T2; T2 wants the monitor.
        Do(1, Monitor(_a, "A:1"));
        Block(1, Operation.Join(_t[2], Timeout.Infinite, "A:2"));
        Block(2, Monitor(_a, "B:1"));
        EndUnused();

        var report = _model.Deadlock();

        Assert.Equal(
            "lock cycle: T1 -> T2 -> T1\n" +
            "  T1 holds @0 (since A:1) and joins T2 at A:2\n" +
            "  T2 wants @0 at B:1",
            report.ToString());
    }

    [Fact]
    public void The_shortest_cycle_is_named_and_the_rest_are_also_blocked()
    {
        // T0 -> T1 -> T2 -> T0 is a cycle of three; T1 -> T3 -> T1 is a cycle of two.
        Do(0, Monitor(_a, "0:1"));
        Do(1, Monitor(_b, "1:1"));
        Do(2, Monitor(_c, "2:1"));
        var d = new object();
        Do(3, Monitor(d, "3:1"));
        Block(0, Monitor(_b, "0:2"));
        Block(1, Monitor(d, "1:2"));
        Block(3, Monitor(_b, "3:2"));
        Block(2, Monitor(_a, "2:2"));

        var report = _model.Deadlock();

        Assert.Equal([1, 3], report.Cycle.Select(c => c.Thread));
        Assert.Equal([0, 2], report.Others.Select(b => b.Thread));
    }

    [Fact]
    public void Threads_waiting_on_nobody_have_no_cycle()
    {
        var ev = _model.EventOf(_a, isSet: false);
        Block(1, Operation.EventWait(ev, Timeout.Infinite, "E:1"));
        Block(2, Operation.Sleep(Timeout.Infinite, "Z:1"));
        Block(0, Operation.Join(_t[1], Timeout.Infinite, "Main:1"));
        EndUnused();

        var report = _model.Deadlock();

        Assert.False(report.HasCycle);
        Assert.Equal(
            "no lock cycle\n" +
            "  T0 joins T1, which has not ended at Main:1\n" +
            "  T1 waits on @0, which is not set at E:1\n" +
            "  T2 sleeps forever at Z:1",
            report.ToString());
        Assert.Empty(report.Blocked.Single(b => b.Thread == 1).WaitsFor);
    }

    [Fact]
    public void A_wait_that_was_never_pulsed_waits_for_nobody()
    {
        Do(1, Monitor(_a, "A:1"));
        _model.Wait(_t[1], _a, Timeout.Infinite, "A:2");
        Do(2, Monitor(_a, "B:1"));
        Do(3, Monitor(_b, "C:1"));
        Block(2, Monitor(_b, "B:2"));
        Block(3, Monitor(_a, "C:2"));
        EndUnused();

        var report = _model.Deadlock();

        Assert.Empty(report.Blocked.Single(b => b.Thread == 1).WaitsFor);
        Assert.Equal([2, 3], report.Cycle.Select(c => c.Thread));
        Assert.Contains("T1 waits on @0 and was never pulsed at A:2", report.ToString());
    }

    [Fact]
    public void Semaphore_holders_are_the_threads_that_took_permits()
    {
        var semaphore = _model.SemaphoreOf(_a, 2);
        Do(1, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:1"));
        Do(2, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:2"));
        Block(3, Operation.SemaphoreWait(semaphore, Timeout.Infinite, "S:3"));

        Assert.Equal([1, 2], _model.Deadlock().Blocked.Single(b => b.Thread == 3).WaitsFor);
        Assert.Equal("S:2", semaphore.HeldSince(_t[2]));
    }
}
