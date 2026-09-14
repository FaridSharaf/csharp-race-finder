using RaceFinder.Log;

namespace RaceFinder;

/// <summary>What <see cref="Finder.Explore"/> found.</summary>
/// <param name="Program">The program's full type name.</param>
/// <param name="Seed">The exploration seed.</param>
/// <param name="Runs">How many runs were tried, the failing one included.</param>
/// <param name="Failure">The log of the first run that did not pass, or null if every run passed.</param>
/// <param name="LogPath">Where that log was written, or null.</param>
public sealed record RunResult(string Program, int Seed, int Runs, RunLog? Failure, string? LogPath)
{
    /// <summary>For a deadlock, who waits for what and the lock cycle, if there is one. The same text is the outcome's message.</summary>
    public Runtime.DeadlockReport? Deadlock { get; init; }

    /// <summary>How exploration ended: PASS if every run passed, otherwise the failing run's outcome.</summary>
    public Outcome Outcome => Failure?.Outcome ?? Outcome.Pass;

    /// <summary>True when a run failed: a bug in the program, not a tool error.</summary>
    public bool FoundBug => Outcome.IsFailure;

    public override string ToString() => Failure is null
        ? $"{Program}: {Runs} runs passed (seed {Seed})"
        : $"{Program}: {LogText.FormatOutcome(Outcome)} in run {Failure.Run} (seed {Seed}, run seed {Failure.RunSeed}), log: {LogPath}" +
          (Outcome.Message is { } message ? $"\n{message}" : "");
}

/// <summary>What <see cref="Finder.Replay(Func{IConcurrentProgram}, RunLog)"/> saw.</summary>
/// <param name="Outcome">How the replayed run ended. TOOL_ERROR if it didn't match the log.</param>
/// <param name="Events">Every event of the replayed run.</param>
public sealed record ReplayResult(Outcome Outcome, IReadOnlyList<LogEvent> Events)
{
    /// <summary>True when the run matched the log event for event and ended the same way.</summary>
    public bool Reproduced => Outcome.Kind != OutcomeKind.ToolError;
}
