using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder;

/// <summary>Settings for <see cref="Finder.Explore"/>.</summary>
public sealed record ExploreOptions
{
    /// <summary>The seed for the whole exploration. Run <c>k</c> uses the <c>k</c>-th number drawn from <c>new Random(Seed)</c>.</summary>
    public int Seed { get; init; } = 42;

    /// <summary>How many runs to try before giving up.</summary>
    public int MaxRuns { get; init; } = 10_000;

    /// <summary>A run that logs more events than this ends as FAIL_STEP_LIMIT.</summary>
    public int MaxSteps { get; init; } = 100_000;

    /// <summary>How long a thread may run between scheduling points before the run is a tool error.</summary>
    public TimeSpan Watchdog { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Where log files go. Defaults to <c>race-finder-logs</c> under the test output folder.
    /// </summary>
    public string LogDirectory { get; init; } = Path.Combine(AppContext.BaseDirectory, "race-finder-logs");

    /// <summary>Write a log for every run, not only for the one that failed. For debugging.</summary>
    public bool WriteEveryRun { get; init; }

    /// <summary>
    /// How runs pick threads. <see cref="SearchKind.Random"/>, the default, is a random walk. With
    /// <see cref="SearchKind.Pct"/>, run 0 is a random run that measures the program, and every later run
    /// is a PCT run whose step estimate <c>k</c> is the most steps any earlier run took.
    /// </summary>
    public SearchKind Search { get; init; } = SearchKind.Random;

    /// <summary>The bug depth for PCT: how many orderings have to line up. Ignored by a random search.</summary>
    public int BugDepth { get; init; } = 3;

    internal RunOptions RunOptions => new() { MaxSteps = MaxSteps, Watchdog = Watchdog };

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRuns, nameof(MaxRuns));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSteps, nameof(MaxSteps));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(BugDepth, nameof(BugDepth));
        if (!Enum.IsDefined(Search))
        {
            throw new ArgumentOutOfRangeException(nameof(Search), Search, "unknown search");
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Watchdog, TimeSpan.Zero, nameof(Watchdog));
        ArgumentException.ThrowIfNullOrWhiteSpace(LogDirectory, nameof(LogDirectory));
    }
}
