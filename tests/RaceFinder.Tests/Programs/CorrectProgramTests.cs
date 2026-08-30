namespace RaceFinder.Tests.Programs;

public sealed class CorrectProgramTests : ProgramTestBase
{
    [Theory]
    [MemberData(nameof(Catalog.CorrectNames), MemberType = typeof(Catalog))]
    public void No_run_fails_within_the_run_budget(string program)
    {
        var result = Finder.Explore(Catalog.Correct[program], Options);

        Assert.True(result.Outcome == Outcome.Pass, result.ToString());
        Assert.Equal(Catalog.MaxRuns, result.Runs);
        Assert.False(Directory.Exists(Logs));
    }
}
