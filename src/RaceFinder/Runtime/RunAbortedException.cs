namespace RaceFinder.Runtime;

/// <summary>
/// Thrown from a hook when the scheduler ends a run early, so the thread unwinds (running its
/// <c>finally</c> blocks) and ends. It is never reported as a failure of the program.
/// </summary>
public sealed class RunAbortedException() : Exception("the race finder ended this run early");
