namespace RaceFinder.Runtime;

/// <summary>
/// The run stopped matching the log it is replaying. <see cref="EventNumber"/> counts from 1, like the
/// log's first column. <see cref="Expected"/> or <see cref="Actual"/> is null when one side had no
/// more events.
/// </summary>
public sealed class ReplayDivergedException(int eventNumber, string? expected, string? actual, string? detail = null)
    : Exception(
        $"replay diverged at event #{eventNumber}" + (detail is null ? "" : $": {detail}") +
        $"\n  expected: {expected ?? "(end of log)"}" +
        $"\n  actual:   {actual ?? "(end of run)"}")
{
    public int EventNumber { get; } = eventNumber;

    public string? Expected { get; } = expected;

    public string? Actual { get; } = actual;
}
