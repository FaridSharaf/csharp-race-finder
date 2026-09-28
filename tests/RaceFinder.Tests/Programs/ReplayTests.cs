using RaceFinder.Log;

namespace RaceFinder.Tests.Programs;

public sealed class ReplayTests : ProgramTestBase
{
    private const int Replays = 50;

    [Theory]
    [MemberData(nameof(Catalog.BuggyNames), MemberType = typeof(Catalog))]
    public void A_found_failure_replays_from_its_file_every_time(string program)
    {
        var buggy = Catalog.Buggy[program];
        var factory = buggy.Factory;
        var found = Finder.Explore(factory, OptionsFor(buggy.Search));
        Assert.True(found.FoundBug, found.ToString());
        var expected = LogReader.ReadFile(found.LogPath!);

        for (var i = 0; i < Replays; i++)
        {
            var replay = Finder.Replay(factory, found.LogPath!);

            Assert.True(replay.Reproduced, $"replay {i}: {replay.Outcome.Message}");
            Assert.True(expected.Outcome.SameAs(replay.Outcome), $"replay {i}: {replay.Outcome}");
            Assert.Equal(expected.Events, replay.Events);
        }
    }
}
