using RaceFinder.Log;

namespace RaceFinder.Tests.Programs;

public sealed class CorrectProgramTests : ProgramTestBase
{
    [Theory]
    [MemberData(nameof(Catalog.CorrectCases), MemberType = typeof(Catalog))]
    public void No_run_fails_within_the_run_budget(string program, SearchKind search)
    {
        var runs = Catalog.CorrectRuns(search);

        var result = Finder.Explore(Catalog.Correct[program], OptionsFor(search) with { MaxRuns = runs });

        Assert.True(result.Outcome == Outcome.Pass, result.ToString());
        Assert.Equal(runs, result.Runs);
        Assert.False(Directory.Exists(Logs));
    }
}
