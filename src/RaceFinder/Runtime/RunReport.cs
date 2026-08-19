using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>How one run ended, and every event it logged up to that point.</summary>
public sealed record RunReport(Outcome Outcome, IReadOnlyList<LogEvent> Events);
