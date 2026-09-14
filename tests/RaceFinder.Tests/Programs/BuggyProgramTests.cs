namespace RaceFinder.Tests.Programs;

public sealed class BuggyProgramTests : ProgramTestBase
{
    [Theory]
    [MemberData(nameof(Catalog.BuggyNames), MemberType = typeof(Catalog))]
    public void The_planted_bug_is_found_within_the_run_budget(string program)
    {
        var (factory, expected) = Catalog.Buggy[program];

        var result = Finder.Explore(factory, Options);

        Assert.True(result.FoundBug, result.ToString());
        Assert.Equal(expected, result.Outcome.Kind);
        Assert.True(File.Exists(result.LogPath));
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
