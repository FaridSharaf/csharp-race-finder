using RaceFinder.Log;
using RaceFinder.Programs.RewriteChecks;
using RaceFinder.Programs.Smoke;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Rewriter;

public class ThreadAndFieldRewriteTests
{
    private const string Checks = "RaceFinder.Programs.RewriteChecks.";

    private static RunReport Run(Func<IConcurrentProgram> factory, int seed) =>
        Scheduler.Run(factory, new RandomStrategy(seed));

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

    private static void AlwaysPasses(Func<IConcurrentProgram> factory, int seeds = 300)
    {
        for (var seed = 0; seed < seeds; seed++)
        {
            var report = Run(factory, seed);
            Assert.True(report.Outcome == Outcome.Pass, $"seed {seed}: {report.Outcome}");
        }
    }

    [Fact]
    public void Plain_thread_code_is_managed_after_rewriting()
    {
        var report = Run(() => new TwoThreadsJoin(), 7);

        Assert.Equal(Outcome.Pass, report.Outcome);
        var kinds = report.Events.Select(e => (e.Thread, e.Kind)).ToList();
        Assert.Contains((0, EventKind.Start), kinds);
        Assert.Contains((1, EventKind.Begin), kinds);
        Assert.Contains((2, EventKind.End), kinds);
        Assert.Equal(["T1", "T2"], report.Events.Where(e => e.Kind == EventKind.Join).Select(e => e.Target));
        Assert.All(report.Events.Where(e => e.Kind == EventKind.Start), e => Assert.StartsWith(typeof(TwoThreadsJoin).FullName + ".Run:", e.Site));
    }

    [Fact]
    public void Rewritten_threads_still_work_outside_a_run()
    {
        new TwoThreadsJoin().Run();
        new ThreadShapes().Run();
        new VolatileShapes().Run();
        new InterlockedCounter().Run();
        new StaticInit().Run();
    }

    [Fact]
    public void A_volatile_increment_can_lose_an_update()
    {
        var (_, report) = Find(() => new VolatileCounter(), OutcomeKind.FailException);

        Assert.Equal("count is 1, expected 2", report.Outcome.Message);
        var accesses = report.Events.Where(e => e.Kind is EventKind.VRead or EventKind.VWrite).ToList();
        Assert.All(accesses, e => Assert.Equal(Checks + "VolatileCounter._count @0", e.Target));

        // Each increment is a read and a write; the rest are Run's own reads for the check.
        var increments = accesses.Where(e => e.Site.StartsWith(Checks + "VolatileCounter.Increment:", StringComparison.Ordinal)).ToList();
        Assert.Equal([EventKind.VRead, EventKind.VRead, EventKind.VWrite, EventKind.VWrite], increments.Select(e => e.Kind).Order());
    }

    [Fact]
    public void A_lost_volatile_update_replays()
    {
        var (_, recorded) = Find(() => new VolatileCounter(), OutcomeKind.FailException);

        var replayed = Scheduler.Run(() => new VolatileCounter(), new ReplayStrategy(recorded.Events));

        Assert.True(recorded.Outcome.SameAs(replayed.Outcome));
        Assert.Equal(recorded.Events, replayed.Events);
    }

    [Fact]
    public void Static_struct_and_generic_volatile_fields_are_hooked()
    {
        AlwaysPasses(() => new VolatileShapes(), seeds: 50);

        var targets = Run(() => new VolatileShapes(), 1).Events.Where(e => e.Kind is EventKind.VRead or EventKind.VWrite).Select(e => e.Target).ToList();
        Assert.Contains(Checks + "VolatileShapes.s_flag", targets);
        Assert.Contains(Checks + "VolatileShapes+Holder.Value", targets);
        Assert.Contains(targets, t => t.StartsWith(Checks + "Box`1.Value @", StringComparison.Ordinal));
    }

    [Fact]
    public void Volatile_read_and_write_calls_can_lose_an_update()
    {
        var (_, report) = Find(() => new VolatileApiCounter(), OutcomeKind.FailException);

        Assert.Contains(report.Events, e => e.Kind == EventKind.VRead && e.Target == Checks + "VolatileApiCounter._count");
        Assert.Contains(report.Events, e => e.Kind == EventKind.VWrite && e.Target == Checks + "VolatileApiCounter._count");
    }

    [Fact]
    public void Interlocked_calls_are_scheduling_points_that_never_lose_an_update()
    {
        AlwaysPasses(() => new InterlockedCounter());

        var targets = Run(() => new InterlockedCounter(), 2).Events.Where(e => e.Kind == EventKind.Atomic).Select(e => e.Target).ToHashSet();
        Assert.Contains(Checks + "InterlockedCounter._count", targets);
        Assert.Contains(Checks + "InterlockedCounter._claimed", targets);
        Assert.Contains(Checks + "InterlockedCounter.s_total", targets);
        Assert.Contains("System.Threading.Interlocked.Increment", targets);
    }

    [Fact]
    public void Parameters_stack_sizes_unsafe_start_and_timed_joins_work_in_a_run()
    {
        var timedJoin = new HashSet<bool>();
        for (var seed = 0; seed < 100; seed++)
        {
            var program = new ThreadShapes();
            var report = Run(() => program, seed);
            Assert.True(report.Outcome == Outcome.Pass, $"seed {seed}: {report.Outcome}");
            timedJoin.Add(program.TimedJoinSawEnd);
        }

        Assert.Equal(2, timedJoin.Count);
    }

    [Fact]
    public void Nothing_inside_a_static_constructor_is_scheduled()
    {
        AlwaysPasses(() => new StaticInit(), seeds: 20);

        // A fresh type would be needed to see the constructor run inside a run; the type above may
        // already be initialized. Either way no event may come from it.
        var report = Run(() => new StaticInit(), 1);
        Assert.DoesNotContain(report.Events, e => e.Site.Contains(".cctor", StringComparison.Ordinal));
    }

    [Fact]
    public void Starting_a_thread_made_outside_rewritten_code_is_a_tool_error()
    {
        var foreign = new Thread(() => { }) { IsBackground = true };

        var report = Run(() => new StartsForeignThread(foreign), 1);

        Assert.Equal(OutcomeKind.ToolError, report.Outcome.Kind);
        Assert.Contains("not created in rewritten code", report.Outcome.Message);
    }
}
