using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

public class ReplayStrategyTests
{
    private readonly List<ManagedThread> _threads;

    public ReplayStrategyTests()
    {
        var model = new SchedulerModel();
        _threads = Enumerable.Range(0, 4).Select(_ => model.AddThread()).ToList();
    }

    private static LogEvent Begin(int thread, int of) => new(thread, EventKind.Begin, "", "", Choice.Picked(of));

    private static LogEvent End(int thread) => new(thread, EventKind.End, "", "", new Choice());

    private static LogEvent Pulse(int thread, int? wakes) => new(thread, EventKind.Pulse, "@0", "P.Put:4", new Choice(Wakes: wakes));

    [Fact]
    public void Picks_the_logged_thread_and_matches_each_event()
    {
        var replay = new ReplayStrategy([Begin(2, 3), End(2), Begin(1, 2)]);

        Assert.Same(_threads[2], replay.PickThread(_threads[..3]));
        replay.Recorded(Begin(2, 3));
        replay.Recorded(End(2));
        Assert.Same(_threads[1], replay.PickThread(_threads[..2]));
        replay.Recorded(Begin(1, 2));
        replay.Finish();

        Assert.Equal(3, replay.Matched);
    }

    [Fact]
    public void Diverges_when_the_logged_thread_is_not_enabled()
    {
        var replay = new ReplayStrategy([End(0), Begin(3, 2)]);
        replay.Recorded(End(0));

        var e = Assert.Throws<ReplayDivergedException>(() => replay.PickThread(_threads[..2]));

        Assert.Equal(2, e.EventNumber);
        Assert.Contains("the log picks T3, but only T0, T1 can go ahead", e.Message);
        Assert.Equal("2\tT3\tBEGIN\t\t\tof 2", e.Expected);
    }

    [Fact]
    public void Diverges_when_a_decision_is_needed_where_the_log_has_none()
    {
        var replay = new ReplayStrategy([End(0)]);

        var e = Assert.Throws<ReplayDivergedException>(() => replay.PickThread(_threads));

        Assert.Equal(1, e.EventNumber);
    }

    [Fact]
    public void Diverges_at_the_first_event_that_differs()
    {
        var replay = new ReplayStrategy([Begin(0, 1), new LogEvent(0, EventKind.VRead, "P._x @0", "P.Run:3", Choice.Picked(1))]);
        replay.Recorded(Begin(0, 1));

        var e = Assert.Throws<ReplayDivergedException>(() =>
            replay.Recorded(new LogEvent(0, EventKind.VRead, "P._x @1", "P.Run:3", Choice.Picked(1))));

        Assert.Equal(2, e.EventNumber);
        Assert.Equal("2\tT0\tVREAD\tP._x @0\tP.Run:3\tof 1", e.Expected);
        Assert.Equal("2\tT0\tVREAD\tP._x @1\tP.Run:3\tof 1", e.Actual);
        Assert.StartsWith("replay diverged at event #2", e.Message);
    }

    [Fact]
    public void Diverges_when_the_run_goes_past_the_end_of_the_log()
    {
        var replay = new ReplayStrategy([End(0)]);
        replay.Recorded(End(0));

        Assert.Throws<ReplayDivergedException>(() => replay.PickThread(_threads));
        var e = Assert.Throws<ReplayDivergedException>(() => replay.Recorded(End(1)));
        Assert.Null(e.Expected);
    }

    [Fact]
    public void Diverges_when_the_run_ends_before_the_log()
    {
        var replay = new ReplayStrategy([End(0), End(1)]);
        replay.Recorded(End(0));

        var e = Assert.Throws<ReplayDivergedException>(replay.Finish);

        Assert.Equal(2, e.EventNumber);
        Assert.Null(e.Actual);
    }

    [Fact]
    public void Picks_the_logged_waiter_for_a_pulse()
    {
        var replay = new ReplayStrategy([Pulse(0, 2)]);

        Assert.Same(_threads[2], replay.PickWaiter(_threads[1..]));
    }

    [Fact]
    public void Diverges_when_the_logged_waiter_is_not_waiting()
    {
        var replay = new ReplayStrategy([Pulse(0, 3)]);

        Assert.Throws<ReplayDivergedException>(() => replay.PickWaiter(_threads[1..3]));
        Assert.Throws<ReplayDivergedException>(() => new ReplayStrategy([Pulse(0, null)]).PickWaiter(_threads[1..3]));
    }

    [Fact]
    public void Replays_what_a_seeded_run_logged()
    {
        // Run a toy schedule with a random strategy, then replay its log.
        static List<LogEvent> Schedule(IStrategy strategy)
        {
            var model = new SchedulerModel();
            var threads = Enumerable.Range(0, 3).Select(_ => model.AddThread()).ToList();
            var log = new List<LogEvent>();
            void Record(LogEvent e)
            {
                log.Add(e);
                strategy.Recorded(e);
            }

            var remaining = threads.ToDictionary(t => t, _ => 4);
            foreach (var t in threads)
            {
                model.Pause(t, Operation.Atomic("P._n", "P.Work:1"));
            }

            while (model.Enabled() is { Count: > 0 } enabled)
            {
                var t = strategy.PickThread(enabled);
                Record(model.Apply(t, enabled.Count).Event);
                if (--remaining[t] == 0)
                {
                    Record(model.End(t));
                }
                else
                {
                    model.Pause(t, Operation.Atomic("P._n", "P.Work:1"));
                }
            }

            return log;
        }

        var recorded = Schedule(new RandomStrategy(1234));
        var replay = new ReplayStrategy(recorded);

        var replayed = Schedule(replay);
        replay.Finish();

        Assert.Equal(recorded, replayed);
        Assert.Equal(15, recorded.Count);
    }
}
