using System.Reflection;
using System.Runtime.CompilerServices;
using RaceFinder.Log;
using RaceFinder.Programs.RewriteChecks;
using RaceFinder.Rewriter;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Rewriter;

public class RewriteTests
{
    private static readonly Assembly Programs = typeof(LockedCounter).Assembly;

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

    private static int Line(string site) => int.Parse(site[(site.LastIndexOf(':') + 1)..]);

    /// <summary>The build output of RaceFinder.Programs before the rewriter ran on it.</summary>
    private static string UnrewrittenPrograms()
    {
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "RaceFinder.Programs", "obj", configuration, "net10.0", "RaceFinder.Programs.dll"));
        Assert.True(File.Exists(path), $"the unrewritten build output is missing: {path}");
        return path;
    }

    /// <summary>Copies an assembly with its PDB and RaceFinder.dll into a new temp folder.</summary>
    private static string CopyToTemp(string dll)
    {
        var dir = Path.Combine(Path.GetTempPath(), "race-finder-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var file in new[] { dll, Path.ChangeExtension(dll, ".pdb"), Path.Combine(AppContext.BaseDirectory, "RaceFinder.dll") })
        {
            File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        }

        return Path.Combine(dir, Path.GetFileName(dll));
    }

    [Fact]
    public void The_programs_assembly_is_marked_as_rewritten()
    {
        Assert.NotNull(Programs.GetCustomAttribute<RaceFinderRewrittenAttribute>());
    }

    [Fact]
    public void Rewritten_code_references_only_reference_assemblies()
    {
        var names = Programs.GetReferencedAssemblies().Select(a => a.Name).ToList();

        Assert.DoesNotContain("System.Private.CoreLib", names);
        Assert.Contains("RaceFinder", names);
    }

    [Fact]
    public void Rewriting_a_rewritten_assembly_changes_nothing()
    {
        var copy = CopyToTemp(Programs.Location);
        var before = File.ReadAllBytes(copy);

        var result = AssemblyRewriter.Rewrite(copy);

        Assert.Equal("already rewritten, no changes", result);
        Assert.Equal(before, File.ReadAllBytes(copy));
    }

    [Fact]
    public void Rewriting_is_deterministic()
    {
        var original = UnrewrittenPrograms();

        // The PDB path is written into the DLL, so both runs rewrite the same file in the same place.
        var copy = CopyToTemp(original);
        var pdb = Path.ChangeExtension(copy, ".pdb");
        var originalDll = File.ReadAllBytes(copy);
        var originalPdb = File.ReadAllBytes(pdb);

        AssemblyRewriter.Rewrite(copy);
        var first = File.ReadAllBytes(copy);
        File.WriteAllBytes(copy, originalDll);
        File.WriteAllBytes(pdb, originalPdb);
        AssemblyRewriter.Rewrite(copy);

        Assert.NotEqual(originalDll, first);
        Assert.Equal(first, File.ReadAllBytes(copy));
    }

    [Fact]
    public void Synchronized_methods_lose_the_flag_and_take_an_explicit_lock()
    {
        var method = typeof(SynchronizedCounter).GetMethod("IncrementInstance", BindingFlags.NonPublic | BindingFlags.Instance)!;

        Assert.False(method.MethodImplementationFlags.HasFlag(MethodImplAttributes.Synchronized));
    }

    [Fact]
    public void Rewritten_code_still_works_outside_a_run()
    {
        new MonitorEdgeCases().Run();
        new LockedCounter().Run();
        new SynchronizedCounter(useStatic: false).Run();
        new SynchronizedCounter(useStatic: true).Run();
        new MonitorBuffer(pulseAll: true).Run();
    }

    [Fact]
    public void The_rewriter_reports_what_it_changed()
    {
        var original = UnrewrittenPrograms();
        var copy = CopyToTemp(original);

        var result = AssemblyRewriter.Rewrite(copy);

        // UsesWaitAsync and UsesAutoResetEvent make the two calls the race finder can't control yet.
        Assert.Matches(@"^\d+ calls, \d+ volatile field accesses, \d+ synchronized methods and \d+ static constructors rewritten; 2 unsupported calls marked$", result);
    }

    [Fact]
    public void Monitor_edge_cases_behave_the_same_inside_a_run()
    {
        AlwaysPasses(() => new MonitorEdgeCases(), seeds: 5);
    }

    [Fact]
    public void A_counter_under_one_lock_never_loses_an_update()
    {
        AlwaysPasses(() => new LockedCounter());
    }

    [Fact]
    public void Locks_are_scheduling_points_with_sites_from_the_pdb()
    {
        var report = Run(() => new LockedCounter(), 1);

        var prefix = typeof(LockedCounter).FullName + ".Increment:";
        var enter = report.Events.First(e => e.Kind == EventKind.MEnter);
        var exit = report.Events.First(e => e.Kind == EventKind.MExit);
        Assert.StartsWith(prefix, enter.Site);
        Assert.StartsWith(prefix, exit.Site);
        Assert.True(Line(enter.Site) > 0, enter.Site);
        Assert.True(Line(exit.Site) > Line(enter.Site), $"{enter.Site} then {exit.Site}");
    }

    [Fact]
    public void Two_separate_locks_can_lose_an_update()
    {
        var (_, report) = Find(() => new SplitLockCounter(), OutcomeKind.FailException);

        Assert.Equal("count is 1, expected 2", report.Outcome.Message);
        Assert.StartsWith(typeof(SplitLockCounter).FullName + ".Run:", report.Outcome.Site);
        Assert.True(Line(report.Outcome.Site!) > 0);
    }

    [Fact]
    public void A_failing_run_of_rewritten_code_replays()
    {
        var (_, recorded) = Find(() => new SplitLockCounter(), OutcomeKind.FailException);

        var replayed = Scheduler.Run(() => new SplitLockCounter(), new ReplayStrategy(recorded.Events));

        Assert.True(recorded.Outcome.SameAs(replayed.Outcome));
        Assert.Equal(recorded.Events, replayed.Events);
    }

    [Fact]
    public void Locks_taken_in_opposite_order_deadlock()
    {
        var (_, report) = Find(() => new NestedLocks(sameOrder: false), OutcomeKind.FailDeadlock);

        Assert.Contains(typeof(NestedLocks).FullName + ".Both:", report.Outcome.Message);
    }

    [Fact]
    public void Locks_taken_in_the_same_order_never_deadlock()
    {
        AlwaysPasses(() => new NestedLocks(sameOrder: true));
    }

    [Theory]
    [InlineData(false, "IncrementInstance")]
    [InlineData(true, "IncrementStatic")]
    public void Synchronized_methods_hold_their_monitor(bool useStatic, string method)
    {
        AlwaysPasses(() => new SynchronizedCounter(useStatic));

        var report = Run(() => new SynchronizedCounter(useStatic), 3);
        Assert.Contains(report.Events, e => e.Kind == EventKind.MEnter && e.Site.StartsWith($"{typeof(SynchronizedCounter).FullName}.{method}:"));
    }

    [Fact]
    public void A_buffer_using_PulseAll_never_gets_stuck()
    {
        AlwaysPasses(() => new MonitorBuffer(pulseAll: true));
    }

    [Fact]
    public void A_buffer_using_Pulse_can_wake_the_wrong_thread()
    {
        var (_, report) = Find(() => new MonitorBuffer(pulseAll: false), OutcomeKind.FailDeadlock);

        Assert.Contains("was never pulsed", report.Outcome.Message);
        Assert.Contains(report.Events, e => e.Kind == EventKind.Wait && e.Site.StartsWith(typeof(MonitorBuffer).FullName!));
    }

    [Fact]
    public void Wait_without_the_lock_throws_at_the_callers_line()
    {
        var report = Run(() => new WaitWithoutLock(), 1);

        Assert.Equal(OutcomeKind.FailException, report.Outcome.Kind);
        Assert.Equal(typeof(SynchronizationLockException).FullName, report.Outcome.ExceptionType);
        Assert.StartsWith(typeof(WaitWithoutLock).FullName + ".Run:", report.Outcome.Site);
        Assert.True(Line(report.Outcome.Site!) > 0);
    }
}
