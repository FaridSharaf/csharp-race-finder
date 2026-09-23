using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Programs;

/// <summary>Exploring with PCT instead of the random walk.</summary>
public sealed class PctSearchTests : ProgramTestBase
{
    private ExploreOptions Pct => Options with { Search = SearchKind.Pct };

    [Theory]
    [MemberData(nameof(Catalog.BuggyNames), MemberType = typeof(Catalog))]
    public void Pct_finds_every_planted_bug(string program)
    {
        var (factory, expected) = Catalog.Buggy[program];

        var result = Finder.Explore(factory, Pct);

        Assert.True(result.FoundBug, result.ToString());
        Assert.Equal(expected, result.Outcome.Kind);
        if (result.Failure!.Run > 0)
        {
            Assert.Equal(SearchKind.Pct, result.Failure.Search.Kind);
            Assert.Equal(3, result.Failure.Search.Depth);
            Assert.True(result.Failure.Search.K > 0);
        }
    }

    [Theory]
    [MemberData(nameof(Catalog.CorrectNames), MemberType = typeof(Catalog))]
    public void Pct_finds_nothing_in_a_correct_program(string program)
    {
        var result = Finder.Explore(Catalog.Correct[program], Pct with { MaxRuns = 2000 });

        Assert.False(result.FoundBug, result.ToString());
        Assert.Equal(2000, result.Runs);
    }

    [Fact]
    public void Run_zero_is_random_and_measures_the_program()
    {
        var result = Finder.Explore(Catalog.Correct["OrderedLocks"], Pct with { MaxRuns = 3, WriteEveryRun = true });

        var logs = Directory.GetFiles(Logs).Order(StringComparer.Ordinal).Select(LogReader.ReadFile).OrderBy(l => l.Run).ToList();
        Assert.Equal([0, 1, 2], logs.Select(l => l.Run));
        Assert.Equal(RunSearch.Random, logs[0].Search);
        Assert.Equal(RunSearch.Pct(3, Finder.Steps(logs[0].Events)), logs[1].Search);
        Assert.Equal(Math.Max(Finder.Steps(logs[0].Events), Finder.Steps(logs[1].Events)), logs[2].Search.K);
        Assert.Contains("search\tpct depth 3 k ", File.ReadAllText(Directory.GetFiles(Logs).Single(f => f.EndsWith("-run1.log", StringComparison.Ordinal))));
        Assert.Equal(3, result.Runs);
    }

    [Fact]
    public void The_same_seed_finds_the_same_run()
    {
        var factory = Catalog.Buggy["CheckThenAct"].Factory;

        var a = Finder.Explore(factory, Pct);
        var b = Finder.Explore(factory, Pct with { LogDirectory = Path.Combine(Logs, "again") });

        Assert.Equal(a.Runs, b.Runs);
        Assert.Equal(File.ReadAllText(a.LogPath!), File.ReadAllText(b.LogPath!));
    }

    [Fact]
    public void A_pct_run_replays_and_can_be_made_again_from_its_run_seed()
    {
        var factory = Catalog.Buggy["LostUpdate"].Factory;
        var result = Finder.Explore(factory, Pct);

        var replay = Finder.Replay(factory, result.LogPath!);
        var again = Scheduler.Run(factory, Finder.Strategy(result.Failure!.Search, result.Failure.RunSeed));

        Assert.True(replay.Reproduced, replay.Outcome.ToString());
        Assert.Equal(result.Failure.Events, again.Events);
    }

    [Fact]
    public void A_bug_depth_below_one_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Finder.Explore(Catalog.Correct["OrderedLocks"], Pct with { BugDepth = 0 }));
    }
}
