using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

public class SchedulerTests
{
    private static RunReport Run(IConcurrentProgram program, int seed, RunOptions? options = null) =>
        Scheduler.Run(() => program, new RandomStrategy(seed), options);

    private static RunReport Run(Func<IConcurrentProgram> factory, int seed, RunOptions? options = null) =>
        Scheduler.Run(factory, new RandomStrategy(seed), options);

    /// <summary>Runs seeds 0, 1, 2, ... until the outcome matches, and returns that seed's report.</summary>
    private static (int Seed, RunReport Report) Find(Func<IConcurrentProgram> factory, OutcomeKind kind, int maxSeeds = 2000)
    {
        for (var seed = 0; seed < maxSeeds; seed++)
        {
            var report = Run(factory, seed);
            Assert.NotEqual(OutcomeKind.ToolError, report.Outcome.Kind);
            if (report.Outcome.Kind == kind)
            {
                return (seed, report);
            }
        }

        Assert.Fail($"no {kind} in {maxSeeds} seeds");
        return default;
    }

    [Fact]
    public void An_empty_program_begins_and_ends_on_T0()
    {
        var report = Run(new Empty(), 1);

        Assert.Equal(Outcome.Pass, report.Outcome);
        Assert.Equal(
            [new LogEvent(0, EventKind.Begin, "", "", Choice.Picked(1)), new LogEvent(0, EventKind.End, "", "", new Choice())],
            report.Events);
    }

    [Fact]
    public void Finds_the_lost_update_and_reports_where_the_check_failed()
    {
        var (_, report) = Find(() => new LostUpdate(), OutcomeKind.FailException);

        var outcome = report.Outcome;
        Assert.Equal(0, outcome.Thread);
        Assert.Equal(typeof(CheckFailedException).FullName, outcome.ExceptionType);
        Assert.StartsWith(typeof(LostUpdate).FullName + ".Run:", outcome.Site);
        Assert.Equal("count is 1, expected 2", outcome.Message);
    }

    [Fact]
    public void Lost_update_passes_under_some_orders()
    {
        Find(() => new LostUpdate(), OutcomeKind.Pass);
    }

    [Fact]
    public void The_same_seed_gives_the_same_run()
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var first = Run(new Buffer(pulseAll: true), seed);
            var second = Run(new Buffer(pulseAll: true), seed);

            Assert.Equal(first.Outcome, second.Outcome);
            Assert.Equal(first.Events, second.Events);
        }
    }

    [Fact]
    public void A_run_replays_to_the_same_events_and_outcome()
    {
        foreach (var kind in new[] { OutcomeKind.FailException, OutcomeKind.Pass })
        {
            var (_, recorded) = Find(() => new LostUpdate(), kind);

            var replayed = Scheduler.Run(() => new LostUpdate(), new ReplayStrategy(recorded.Events));

            Assert.True(recorded.Outcome.SameAs(replayed.Outcome), $"{recorded.Outcome} vs {replayed.Outcome}");
            Assert.Equal(recorded.Events, replayed.Events);
        }
    }

    [Fact]
    public void A_pulse_choice_replays_too()
    {
        for (var seed = 0; seed < 30; seed++)
        {
            var recorded = Run(new Buffer(pulseAll: false), seed);
            var replayed = Scheduler.Run(() => new Buffer(pulseAll: false), new ReplayStrategy(recorded.Events));

            Assert.True(recorded.Outcome.SameAs(replayed.Outcome));
            Assert.Equal(recorded.Events, replayed.Events);
        }
    }

    [Fact]
    public void Replaying_a_log_that_does_not_match_is_a_tool_error()
    {
        var recorded = Run(new LostUpdate(), 3);
        var events = recorded.Events.ToList();
        var i = events.FindIndex(e => e.Kind == EventKind.VRead);
        events[i] = events[i] with { Site = "Somewhere.Else:9" };

        var replayed = Scheduler.Run(() => new LostUpdate(), new ReplayStrategy(events));

        Assert.Equal(OutcomeKind.ToolError, replayed.Outcome.Kind);
        Assert.Contains($"replay diverged at event #{i + 1}", replayed.Outcome.Message);
    }

    [Fact]
    public void Replaying_a_log_that_is_too_long_is_a_tool_error()
    {
        var recorded = Run(new Empty(), 1);

        var replayed = Scheduler.Run(() => new Empty(), new ReplayStrategy([.. recorded.Events, .. recorded.Events]));

        Assert.Equal(OutcomeKind.ToolError, replayed.Outcome.Kind);
        Assert.Contains("the run ended before the log did", replayed.Outcome.Message);
    }

    [Fact]
    public void Finds_a_lock_order_deadlock_and_describes_it()
    {
        var (_, report) = Find(() => new LockOrder(sameOrder: false), OutcomeKind.FailDeadlock);

        Assert.StartsWith("lock cycle: T1 -> T2 -> T1\n", report.Outcome.Message);
        Assert.Contains("  T1 holds @0 (since Left:1) and wants @1 at Left:2", report.Outcome.Message);
        Assert.Contains("  T2 holds @1 (since Right:1) and wants @0 at Right:2", report.Outcome.Message);
        Assert.Contains("also blocked:\n  T0 joins T1, which has not ended", report.Outcome.Message);
        Assert.Equal(report.Deadlock!.ToString(), report.Outcome.Message);
    }

    [Fact]
    public void Locks_taken_in_the_same_order_never_deadlock()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            Assert.Equal(Outcome.Pass, Run(new LockOrder(sameOrder: true), seed).Outcome);
        }
    }

    [Fact]
    public void An_exception_on_a_worker_thread_is_a_failure_not_a_crash()
    {
        var report = Run(new ThrowingWorker(), 5);

        Assert.Equal(OutcomeKind.FailException, report.Outcome.Kind);
        Assert.Equal(1, report.Outcome.Thread);
        Assert.Equal(typeof(InvalidOperationException).FullName, report.Outcome.ExceptionType);
        Assert.Contains(nameof(ThrowingWorker), report.Outcome.Site);
    }

    [Fact]
    public void A_buffer_with_pulse_all_never_gets_stuck()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            Assert.Equal(Outcome.Pass, Run(new Buffer(pulseAll: true), seed).Outcome);
        }
    }

    [Fact]
    public void A_buffer_with_pulse_can_wake_the_wrong_thread_and_deadlock()
    {
        var (_, report) = Find(() => new Buffer(pulseAll: false), OutcomeKind.FailDeadlock);

        Assert.Contains("was never pulsed", report.Outcome.Message);
        Assert.Contains(report.Events, e => e.Kind == EventKind.Pulse && e.Choice.Wakes is not null);
    }

    [Fact]
    public void A_run_that_never_ends_hits_the_step_limit()
    {
        var report = Run(new SpinForever(), 1, new RunOptions { MaxSteps = 500 });

        Assert.Equal(OutcomeKind.FailStepLimit, report.Outcome.Kind);
        Assert.Equal(500, report.Events.Count);
    }

    [Fact]
    public void A_thread_blocked_where_the_scheduler_cannot_see_trips_the_watchdog()
    {
        using var gate = new ManualResetEventSlim();
        var report = Run(new BlocksOnRealEvent(gate), 1, new RunOptions { Watchdog = TimeSpan.FromMilliseconds(300) });
        gate.Set();

        Assert.Equal(OutcomeKind.ToolError, report.Outcome.Kind);
        Assert.Contains("watchdog: T1 did not pause or end", report.Outcome.Message);

        // The stuck thread does not get in the way of the next run.
        Assert.Equal(Outcome.Pass, Run(new LostUpdate(), 0).Outcome.Kind == OutcomeKind.ToolError ? null : Outcome.Pass);
    }

    [Fact]
    public void Rewritten_code_on_an_unmanaged_thread_is_a_tool_error()
    {
        var report = Run(new UsesThreadPool(), 1);

        Assert.Equal(OutcomeKind.ToolError, report.Outcome.Kind);
        Assert.Contains("thread pool thread", report.Outcome.Message);
        Assert.Contains("queues continuations to the pool itself", report.Outcome.Message);
    }

    [Fact]
    public void Waiting_without_the_lock_throws_like_dotnet_does()
    {
        var report = Run(new WaitWithoutLock(), 1);

        Assert.Equal(OutcomeKind.FailException, report.Outcome.Kind);
        Assert.Equal(typeof(SynchronizationLockException).FullName, report.Outcome.ExceptionType);
        Assert.StartsWith(typeof(WaitWithoutLock).FullName + ".Run:", report.Outcome.Site);
    }

    [Fact]
    public void A_timed_join_returns_false_or_true_depending_on_the_order()
    {
        var results = new HashSet<bool>();
        for (var seed = 0; seed < 50 && results.Count < 2; seed++)
        {
            var program = new TimedJoin();
            Assert.Equal(Outcome.Pass, Run(program, seed).Outcome);
            results.Add(program.Joined);
        }

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void A_timed_wait_that_nobody_pulses_times_out()
    {
        var report = Run(new TimedWait(), 1);

        Assert.Equal(Outcome.Pass, report.Outcome);
        Assert.Contains(report.Events, e => e.Kind == EventKind.Wake && e.Choice.Timeout);
    }

    [Fact]
    public void TryEnter_fails_when_another_thread_holds_the_lock()
    {
        var results = new HashSet<bool>();
        for (var seed = 0; seed < 100 && results.Count < 2; seed++)
        {
            var program = new TryEnterBusy();
            var report = Run(program, seed);
            Assert.Equal(Outcome.Pass, report.Outcome);
            results.Add(program.GotIt);
            if (!program.GotIt)
            {
                Assert.Contains(report.Events, e => e.Kind == EventKind.MTry && e.Choice.Busy);
            }
        }

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void A_lock_body_that_throws_still_releases_a_reentrant_lock()
    {
        for (var seed = 0; seed < 20; seed++)
        {
            Assert.Equal(Outcome.Pass, Run(new ThrowInsideLock(), seed).Outcome);
        }
    }

    [Fact]
    public void Every_thread_has_ended_when_an_aborted_run_returns()
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var threads = new List<Thread>();
            var report = Run(new Deadlocks(threads), seed);
            Assert.NotEqual(OutcomeKind.ToolError, report.Outcome.Kind);

            Assert.All(threads, t => Assert.True(t.Join(TimeSpan.FromSeconds(5)), "a thread of the run is still alive"));
        }
    }

    [Fact]
    public void Hooks_do_the_real_operation_outside_a_run()
    {
        var obj = new object();
        var taken = false;
        Hooks.MonitorEnter(obj, ref taken, "S:1");
        Assert.True(taken && Monitor.IsEntered(obj));
        Assert.False(Hooks.MonitorWait(obj, 1, "S:2"));
        Hooks.MonitorPulseAll(obj, "S:3");
        Hooks.MonitorExit(obj, "S:4");
        Assert.False(Monitor.IsEntered(obj));

        var ran = false;
        var thread = Hooks.NewThread(() => ran = true, "S:5");
        Hooks.ThreadStart(thread, "S:6");
        Hooks.ThreadJoin(thread, "S:7");
        Hooks.VolatileRead(this, "F", "S:8");
        Hooks.Atomic("F", "S:9");

        Assert.True(ran);
    }

    [Fact]
    public void Hooks_check_their_arguments_like_the_real_calls()
    {
        Assert.Throws<ArgumentNullException>(() => Hooks.MonitorEnter(null!, "S:1"));
        Assert.Throws<SynchronizationLockException>(() => Hooks.MonitorExit(new object(), "S:1"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Hooks.MonitorWait(new object(), -2, "S:1"));
        Assert.Throws<ArgumentNullException>(() => Hooks.NewThread((ThreadStart)null!, "S:1"));
    }

    [Fact]
    public void A_run_cannot_start_inside_another_run()
    {
        var report = Run(new Nested(), 1);

        Assert.Equal(OutcomeKind.FailException, report.Outcome.Kind);
        Assert.Equal(typeof(InvalidOperationException).FullName, report.Outcome.ExceptionType);
    }

    private sealed class Nested : IConcurrentProgram
    {
        public void Run() => Scheduler.Run(() => new Empty(), new RandomStrategy(0));
    }
}
