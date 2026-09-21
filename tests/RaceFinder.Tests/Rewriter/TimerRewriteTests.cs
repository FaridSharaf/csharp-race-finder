using RaceFinder.Log;
using RaceFinder.Programs.RewriteChecks;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Rewriter;

/// <summary>Timers on the virtual clock, each with its own managed thread.</summary>
public class TimerRewriteTests
{
    private const string Checks = "RaceFinder.Programs.RewriteChecks.";

    private static RunReport Run(Func<IConcurrentProgram> factory, int seed) =>
        Scheduler.Run(factory, new RandomStrategy(seed));

    private static List<RunReport> AlwaysPasses(Func<IConcurrentProgram> factory, int seeds = 200)
    {
        var reports = new List<RunReport>();
        for (var seed = 0; seed < seeds; seed++)
        {
            var report = Run(factory, seed);
            Assert.True(report.Outcome == Outcome.Pass, $"seed {seed}: {report.Outcome}");
            reports.Add(report);
        }

        return reports;
    }

    [Fact]
    public void A_one_shot_timer_fires_at_its_due_time()
    {
        var reports = AlwaysPasses(() => new TimerFiresOnce());

        var events = reports[0].Events;
        var start = events.Single(e => e.Kind == EventKind.Start);
        Assert.Equal("T1", start.Target);
        Assert.StartsWith(Checks + "TimerFiresOnce.Run:", start.Site);
        Assert.Equal(EventKind.Sleep, events.First(e => e.Thread == 1).Kind);
        Assert.Contains(events, e => e is { Thread: 1, Kind: EventKind.Sleep, Target: "@0" } && e.Choice!.Clock == 100);
        Assert.Contains(events, e => e is { Thread: 0, Kind: EventKind.TStop, Target: "@0" });
        Assert.All(reports, r => Assert.Equal(100, r.Events.Max(e => e.Choice?.Clock)));
    }

    [Fact]
    public void A_periodic_timer_does_not_keep_the_run_alive()
    {
        var reports = AlwaysPasses(() => new PeriodicTimerCounter());

        Assert.All(reports, r => Assert.DoesNotContain(r.Events, e => e is { Thread: 1, Kind: EventKind.End }));
        var firings = reports.Select(r => r.Events.Count(e => e is { Thread: 1, Kind: EventKind.Sleep })).ToList();
        Assert.All(firings, f => Assert.True(f >= 1));
        Assert.Contains(3, firings);
    }

    [Fact]
    public void Change_rearms_a_timer_and_is_logged()
    {
        var reports = AlwaysPasses(() => new TimerChanges());

        var changes = reports[0].Events.Where(e => e.Kind == EventKind.TChange).Select(e => (e.Thread, e.Target)).ToList();
        Assert.Equal([(0, "@0 due 50ms"), (1, "@0 due 20ms")], changes);
        Assert.All(reports, r => Assert.Equal(70, r.Events.Max(e => e.Choice?.Clock)));
    }

    [Fact]
    public void An_exception_in_a_callback_fails_on_the_timer_thread()
    {
        var report = Run(() => new TimerCallbackThrows(), 3);

        Assert.Equal(OutcomeKind.FailException, report.Outcome.Kind);
        Assert.Equal(1, report.Outcome.Thread);
        Assert.Equal("boom in the timer", report.Outcome.Message);
    }

    [Fact]
    public void Waiting_for_a_stopped_timer_is_a_deadlock()
    {
        var report = Run(() => new StoppedTimerWait(), 1);

        Assert.Equal(OutcomeKind.FailDeadlock, report.Outcome.Kind);
        Assert.Contains(report.Events, e => e is { Kind: EventKind.TChange, Target: "@0 stopped" });
        Assert.Contains("T1 is the thread of timer @0, which is not due", report.Outcome.Message);
        Assert.False(report.Deadlock!.HasCycle);
    }

    [Fact]
    public void Timer_runs_replay()
    {
        foreach (var factory in new Func<IConcurrentProgram>[] { () => new PeriodicTimerCounter(), () => new TimerChanges() })
        {
            var report = Run(factory, 11);
            var replayed = Scheduler.Run(factory, new ReplayStrategy(report.Events));

            Assert.Equal(report.Outcome, replayed.Outcome);
            Assert.Equal(report.Events, replayed.Events);
        }
    }

    [Fact]
    public void Timers_work_outside_a_run()
    {
        new TimerFiresOnce().Run();
        new TimerChanges().Run();
    }
}
