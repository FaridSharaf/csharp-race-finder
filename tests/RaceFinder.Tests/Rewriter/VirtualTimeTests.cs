using System.Diagnostics;
using RaceFinder.Log;
using RaceFinder.Programs.RewriteChecks;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Rewriter;

/// <summary>Sleeps and clocks on the virtual clock, end to end.</summary>
public class VirtualTimeTests
{
    private static RunReport Run(Func<IConcurrentProgram> factory, int seed) =>
        Scheduler.Run(factory, new RandomStrategy(seed));

    [Fact]
    public void A_minute_of_sleep_takes_no_real_time()
    {
        var clock = Stopwatch.StartNew();

        var report = Run(() => new LongSleep(), 1);

        Assert.Equal(Outcome.Pass, report.Outcome);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"the run took {clock.Elapsed}");
    }

    [Fact]
    public void Sleeps_end_at_their_deadlines_in_order()
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var report = Run(() => new SleepDeadlines(), seed);

            Assert.True(report.Outcome == Outcome.Pass, $"seed {seed}: {report.Outcome}");
            var clocks = report.Events.Where(e => e.Kind == EventKind.Sleep).Select(e => e.Choice!.Clock).OfType<long>().ToList();
            Assert.Equal(clocks.Order(), clocks);
        }
    }

    [Fact]
    public void Clocks_read_the_same_in_a_run_and_its_replay()
    {
        foreach (var seed in new[] { 3, 17, 29 })
        {
            var report = Run(() => new VirtualSleeps(), seed);
            var replayed = Scheduler.Run(() => new VirtualSleeps(), new ReplayStrategy(report.Events));

            // VirtualSleeps checks every clock against the time slept, so a pass on both sides means they agree.
            Assert.Equal(Outcome.Pass, report.Outcome);
            Assert.Equal(Outcome.Pass, replayed.Outcome);
            Assert.Equal(report.Events, replayed.Events);
        }
    }

    [Fact]
    public void An_endless_sleep_is_a_deadlock()
    {
        var report = Run(() => new SleepForever(), 1);

        Assert.Equal(OutcomeKind.FailDeadlock, report.Outcome.Kind);
        Assert.False(report.Deadlock!.HasCycle);
        Assert.Contains("T1 sleeps forever at", report.Outcome.Message);
    }
}
