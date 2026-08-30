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
    public void A_deadlock_says_what_each_thread_waits_for()
    {
        var result = Finder.Explore(Catalog.Buggy["LockOrderDeadlock"].Factory, Options);

        Assert.Equal(OutcomeKind.FailDeadlock, result.Outcome.Kind);
        Assert.Matches(@"T1 wants to enter @\d, owned by T2 at ", result.Outcome.Message);
        Assert.Matches(@"T2 wants to enter @\d, owned by T1 at ", result.Outcome.Message);
    }
}
