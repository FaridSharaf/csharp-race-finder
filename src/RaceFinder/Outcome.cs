namespace RaceFinder;

public enum OutcomeKind
{
    /// <summary>Every managed thread ended normally.</summary>
    Pass,

    /// <summary>Some thread threw, for example a failed <see cref="Check.That"/>.</summary>
    FailException,

    /// <summary>Threads remain, but none of them can go ahead.</summary>
    FailDeadlock,

    /// <summary>The run went past the step limit.</summary>
    FailStepLimit,

    /// <summary>The tool lost control of the run. Not a bug in the program.</summary>
    ToolError,
}

/// <summary>
/// How a run ended. For <see cref="OutcomeKind.FailException"/> it also names the thread,
/// the exception type and the site where the exception was thrown.
/// </summary>
public sealed record Outcome(
    OutcomeKind Kind,
    int? Thread = null,
    string? ExceptionType = null,
    string? Site = null,
    string? Message = null)
{
    public static Outcome Pass { get; } = new(OutcomeKind.Pass);

    /// <summary>True for the FAIL_* kinds: a bug found in the program.</summary>
    public bool IsFailure => Kind is OutcomeKind.FailException or OutcomeKind.FailDeadlock or OutcomeKind.FailStepLimit;

    /// <summary>
    /// Compares everything except <see cref="Message"/>. Replay uses this: messages can
    /// contain values that differ between runs, but the kind, thread, type and site must not.
    /// </summary>
    public bool SameAs(Outcome other) => this with { Message = null } == other with { Message = null };
}
