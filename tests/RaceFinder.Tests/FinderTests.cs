using RaceFinder.Log;
using RaceFinder.Programs.RewriteChecks;

namespace RaceFinder.Tests;

public sealed class FinderTests : IDisposable
{
    private readonly string _logs = Path.Combine(Path.GetTempPath(), "race-finder-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_logs))
        {
            Directory.Delete(_logs, recursive: true);
        }
    }

    private ExploreOptions Options(int seed = 42, int maxRuns = 10_000) => new() { Seed = seed, MaxRuns = maxRuns, LogDirectory = _logs };

    [Fact]
    public void Explore_finds_a_lost_update_and_writes_its_log()
    {
        var result = Finder.Explore(() => new VolatileCounter(), Options());

        Assert.True(result.FoundBug);
        Assert.Equal(OutcomeKind.FailException, result.Outcome.Kind);
        Assert.Equal(typeof(VolatileCounter).FullName, result.Program);
        Assert.Equal(Path.Combine(_logs, $"VolatileCounter-seed42-run{result.Failure!.Run}.log"), result.LogPath);
        Assert.Equal(result.Runs, result.Failure.Run + 1);

        var written = LogReader.ReadFile(result.LogPath!);
        Assert.Equal(typeof(VolatileCounter).FullName, written.Program);
        Assert.Equal(42, written.Seed);
        Assert.Equal(result.Failure.Events, written.Events);
        Assert.Equal(result.Failure.Outcome, written.Outcome);
    }

    [Fact]
    public void Run_seeds_come_from_the_exploration_seed()
    {
        var result = Finder.Explore(() => new VolatileCounter(), Options(seed: 7));

        var master = new Random(7);
        var expected = 0;
        for (var run = 0; run <= result.Failure!.Run; run++)
        {
            expected = master.Next();
        }

        Assert.Equal(expected, result.Failure.RunSeed);
    }

    [Fact]
    public void The_same_seed_finds_the_same_run_with_the_same_log()
    {
        var first = Finder.Explore(() => new SplitLockCounter(), Options(seed: 3));
        var firstText = File.ReadAllText(first.LogPath!);
        var second = Finder.Explore(() => new SplitLockCounter(), Options(seed: 3));

        Assert.Equal(first.Runs, second.Runs);
        Assert.Equal(firstText, File.ReadAllText(second.LogPath!));
    }

    [Fact]
    public void A_correct_program_passes_every_run_and_writes_nothing()
    {
        var result = Finder.Explore(() => new LockedCounter(), Options(maxRuns: 500));

        Assert.False(result.FoundBug);
        Assert.Equal(Outcome.Pass, result.Outcome);
        Assert.Equal(500, result.Runs);
        Assert.Null(result.LogPath);
        Assert.False(Directory.Exists(_logs));
    }

    [Fact]
    public void Every_run_can_be_written_for_debugging()
    {
        Finder.Explore(() => new LockedCounter(), Options(maxRuns: 5) with { WriteEveryRun = true });

        Assert.Equal(
            Enumerable.Range(0, 5).Select(k => $"LockedCounter-seed42-run{k}.log"),
            Directory.GetFiles(_logs).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_tool_error_stops_exploration_and_is_not_a_bug()
    {
        var result = Finder.Explore(() => new StartsForeignThread(new Thread(() => { }) { IsBackground = true }), Options());

        Assert.Equal(OutcomeKind.ToolError, result.Outcome.Kind);
        Assert.False(result.FoundBug);
        Assert.Equal(1, result.Runs);
        Assert.True(File.Exists(result.LogPath));
    }

    [Fact]
    public void A_failure_replays_from_its_file_every_time()
    {
        var found = Finder.Explore(() => new MonitorBuffer(pulseAll: false), Options());
        Assert.Equal(OutcomeKind.FailDeadlock, found.Outcome.Kind);

        for (var i = 0; i < 20; i++)
        {
            var replay = Finder.Replay(() => new MonitorBuffer(pulseAll: false), found.LogPath!);

            Assert.True(replay.Reproduced, replay.Outcome.Message);
            Assert.True(found.Outcome.SameAs(replay.Outcome));
            Assert.Equal(found.Failure!.Events, replay.Events);
        }
    }

    [Fact]
    public void Replay_refuses_a_log_for_another_program()
    {
        var found = Finder.Explore(() => new VolatileCounter(), Options());

        var replay = Finder.Replay(() => new VolatileApiCounter(), found.Failure!);

        Assert.False(replay.Reproduced);
        Assert.Contains("the log is for", replay.Outcome.Message);
    }

    [Fact]
    public void Replay_notices_when_the_run_ends_differently()
    {
        var found = Finder.Explore(() => new VolatileCounter(), Options());
        var edited = new RunLog
        {
            Program = found.Failure!.Program,
            Seed = found.Failure.Seed,
            Run = found.Failure.Run,
            RunSeed = found.Failure.RunSeed,
            Outcome = found.Failure.Outcome with { Site = "Somewhere.Else:1" },
            Events = found.Failure.Events,
        };

        var replay = Finder.Replay(() => new VolatileCounter(), edited);

        Assert.False(replay.Reproduced);
        Assert.Contains("but the log ended as", replay.Outcome.Message);
    }

    [Fact]
    public void Replay_reports_where_a_changed_log_diverges()
    {
        var found = Finder.Explore(() => new VolatileCounter(), Options());
        var events = found.Failure!.Events.ToList();
        var i = events.FindIndex(e => e.Kind == EventKind.VWrite);
        events[i] = events[i] with { Target = "Other._field @0" };

        var replay = Finder.Replay(() => new VolatileCounter(), new RunLog
        {
            Program = found.Program,
            Seed = 42,
            Run = 0,
            RunSeed = 0,
            Outcome = found.Outcome,
            Events = events,
        });

        Assert.False(replay.Reproduced);
        Assert.Contains($"replay diverged at event #{i + 1}", replay.Outcome.Message);
    }

    [Fact]
    public void Options_are_checked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Finder.Explore(() => new LockedCounter(), Options(maxRuns: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Finder.Explore(() => new LockedCounter(), Options() with { Watchdog = TimeSpan.Zero }));
    }

    [Fact]
    public void Results_read_well()
    {
        var found = Finder.Explore(() => new VolatileCounter(), Options());
        var passed = Finder.Explore(() => new LockedCounter(), Options(maxRuns: 3));

        Assert.Contains("FAIL_EXCEPTION T0 RaceFinder.CheckFailedException", found.ToString());
        Assert.Contains("count is 1, expected 2", found.ToString());
        Assert.Equal($"{typeof(LockedCounter).FullName}: 3 runs passed (seed 42)", passed.ToString());
    }
}
