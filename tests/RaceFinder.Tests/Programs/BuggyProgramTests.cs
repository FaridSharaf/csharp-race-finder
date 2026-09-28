using RaceFinder.Log;

namespace RaceFinder.Tests.Programs;

public sealed class BuggyProgramTests : ProgramTestBase
{
    [Theory]
    [MemberData(nameof(Catalog.BuggyCases), MemberType = typeof(Catalog))]
    public void The_planted_bug_is_found_within_the_run_budget(string program, SearchKind search)
    {
        var buggy = Catalog.Buggy[program];

        var result = Finder.Explore(buggy.Factory, OptionsFor(search));

        Assert.True(result.FoundBug, result.ToString());
        Assert.Equal(buggy.Expected, result.Outcome.Kind);
        Assert.True(File.Exists(result.LogPath));
    }

    [Theory]
    [InlineData("LockScopeDeadlock")]
    [InlineData("MixedDeadlock")]
    public void A_deadlock_across_primitives_names_its_cycle(string program)
    {
        var result = Finder.Explore(Catalog.Buggy[program].Factory, Options);

        Assert.Equal([1, 2], result.Deadlock!.Cycle.Select(c => c.Thread));
        Assert.StartsWith("lock cycle: T1 -> T2 -> T1\n", result.Outcome.Message);
    }

    [Fact]
    public void The_mixed_deadlock_cycle_runs_through_a_lock_and_a_semaphore()
    {
        var result = Finder.Explore(Catalog.Buggy["MixedDeadlock"].Factory, Options);

        var wants = result.Deadlock!.Cycle.Select(c => c.Wants).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(2, wants.Count);
        Assert.StartsWith("waits on @", wants[0]);
        Assert.StartsWith("wants @", wants[1]);
    }

    [Theory]
    [InlineData("SemaphoreLeak", "has no permits left")]
    [InlineData("LostSignal", "which is not set")]
    public void A_wait_nobody_can_end_has_no_cycle(string program, string why)
    {
        var result = Finder.Explore(Catalog.Buggy[program].Factory, Options);

        Assert.False(result.Deadlock!.HasCycle);
        Assert.StartsWith("no lock cycle\n", result.Outcome.Message);
        Assert.Contains(why, result.Outcome.Message);
    }

    [Fact]
    public void Sleeping_instead_of_joining_fails_on_the_virtual_clock()
    {
        var result = Finder.Explore(Catalog.Buggy["SleepToStart"].Factory, Options);

        Assert.Equal("result is 0 after sleeping 100 ms, expected 42", result.Outcome.Message);
        Assert.Contains(result.Failure!.Events, e => e is { Kind: EventKind.Sleep, Target: "100ms" } && e.Choice!.Clock == 100);
    }

    [Fact]
    public void A_lock_order_deadlock_names_the_cycle()
    {
        var result = Finder.Explore(Catalog.Buggy["LockOrderDeadlock"].Factory, Options);

        Assert.Equal(OutcomeKind.FailDeadlock, result.Outcome.Kind);
        Assert.Equal([1, 2], result.Deadlock!.Cycle.Select(c => c.Thread));
        Assert.All(result.Deadlock.Cycle, c => Assert.NotNull(c.HeldSince));
        Assert.StartsWith("lock cycle: T1 -> T2 -> T1", result.Outcome.Message);
    }

    [Fact]
    public void A_lost_pulse_has_no_cycle_and_says_who_was_never_pulsed()
    {
        var result = Finder.Explore(Catalog.Buggy["PulseWrongThread"].Factory, Options);

        Assert.False(result.Deadlock!.HasCycle);
        Assert.StartsWith("no lock cycle\n", result.Outcome.Message);
        Assert.Contains("was never pulsed", result.Outcome.Message);
    }
}
