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

    internal RunOptions RunOptions => new() { MaxSteps = MaxSteps, Watchdog = Watchdog };

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRuns, nameof(MaxRuns));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSteps, nameof(MaxSteps));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Watchdog, TimeSpan.Zero, nameof(Watchdog));
        ArgumentException.ThrowIfNullOrWhiteSpace(LogDirectory, nameof(LogDirectory));
    }
}
