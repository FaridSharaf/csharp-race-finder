namespace RaceFinder.Log;

/// <summary>
/// Everything recorded about one run: where it came from, how it ended, and every event in order.
/// </summary>
public sealed class RunLog
{
    /// <summary>The version <see cref="LogWriter"/> writes. <see cref="LogReader"/> also reads version 1.</summary>
    public const int FormatVersion = 2;

    /// <summary>The oldest version <see cref="LogReader"/> still reads.</summary>
    public const int OldestVersion = 1;

    public required string Program { get; init; }

    /// <summary>The seed passed to <c>Explore</c>.</summary>
    public required int Seed { get; init; }

    /// <summary>The index of this run within the exploration, counted from 0.</summary>
    public required int Run { get; init; }

    /// <summary>The seed this run's strategy was created with.</summary>
    public required int RunSeed { get; init; }

    /// <summary>The search that made the run. Version 1 logs were always made by a random search.</summary>
    public RunSearch Search { get; init; } = RunSearch.Random;

    public required Outcome Outcome { get; init; }

    public required IReadOnlyList<LogEvent> Events { get; init; }
}
