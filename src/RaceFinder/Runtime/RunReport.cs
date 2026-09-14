using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>How one run ended, and every event it logged up to that point.</summary>
/// <param name="Outcome">How the run ended.</param>
/// <param name="Events">Every event, in order.</param>
/// <param name="Deadlock">For FAIL_DEADLOCK, who waits for what, and the lock cycle if there is one.</param>
public sealed record RunReport(Outcome Outcome, IReadOnlyList<LogEvent> Events, DeadlockReport? Deadlock = null);
