namespace RaceFinder.Runtime;

/// <summary>Limits for one run.</summary>
public sealed record RunOptions
{
    /// <summary>A run that logs more events than this ends as FAIL_STEP_LIMIT.</summary>
    public int MaxSteps { get; init; } = 100_000;

    /// <summary>
    /// How long a granted thread may run before it pauses or ends, and how long an aborted run may
    /// take to unwind. Past it the run ends as TOOL_ERROR.
    /// </summary>
    public TimeSpan Watchdog { get; init; } = TimeSpan.FromSeconds(10);
}
