using RaceFinder.Log;

namespace RaceFinder.Tests.Programs;

/// <summary>
/// The same seed must find the same run with the same log, here and on every other machine. The
/// golden logs were made with seed 42; CI compares them on Linux and Windows. Set
/// <c>RACEFINDER_UPDATE_GOLDEN=1</c> to write them again after changing a program on purpose.
/// </summary>
public sealed class DeterminismTests : ProgramTestBase
{
    private static bool Update => Environment.GetEnvironmentVariable("RACEFINDER_UPDATE_GOLDEN") == "1";

    [Theory]
    [MemberData(nameof(Catalog.BuggyNames), MemberType = typeof(Catalog))]
    public void Exploring_twice_finds_the_same_run_and_log(string program)
    {
        var buggy = Catalog.Buggy[program];

        var first = Finder.Explore(buggy.Factory, OptionsFor(buggy.Search));
        var firstText = File.ReadAllText(first.LogPath!);
        var second = Finder.Explore(buggy.Factory, OptionsFor(buggy.Search));

        Assert.Equal(first.Runs, second.Runs);
        Assert.Equal(firstText, File.ReadAllText(second.LogPath!));
    }

    [Theory]
    [MemberData(nameof(Catalog.BuggyNames), MemberType = typeof(Catalog))]
    public void The_log_matches_the_golden_file(string program)
    {
        var buggy = Catalog.Buggy[program];
        var found = Finder.Explore(buggy.Factory, OptionsFor(buggy.Search));
        var actual = LogWriter.ToText(found.Failure!);
        var golden = Path.Combine(Catalog.GoldenDirectory, program + ".log");

        if (Update)
        {
            Directory.CreateDirectory(Catalog.GoldenDirectory);
            File.WriteAllText(golden, actual);
            return;
        }

        Assert.True(File.Exists(golden), $"no golden log at {golden}; run with RACEFINDER_UPDATE_GOLDEN=1 to make it");
        Assert.Equal(Normalize(File.ReadAllText(golden)), Normalize(actual));
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
