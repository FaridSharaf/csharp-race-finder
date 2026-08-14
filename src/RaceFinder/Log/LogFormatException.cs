namespace RaceFinder.Log;

/// <summary>
/// The text is not a valid run log. <see cref="Line"/> is the 1-based line where reading stopped.
/// </summary>
public sealed class LogFormatException(int line, string problem)
    : Exception($"line {line}: {problem}")
{
    public int Line { get; } = line;

    public string Problem { get; } = problem;
}
