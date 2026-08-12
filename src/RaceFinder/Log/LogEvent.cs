namespace RaceFinder.Log;

/// <summary>
/// One line of the run log.
/// </summary>
/// <param name="Thread">The managed thread id: 0 for T0, 1 for T1, and so on.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Target">A thread id (<c>T1</c>), an object id (<c>@0</c>), or a field and an object id. Empty when there is none.</param>
/// <param name="Site">Type, method and line, for example <c>LostUpdate.Increment:17</c>. Empty when there is none.</param>
/// <param name="Choice">The decision made at this event, or <see cref="Choice"/> with no values.</param>
public sealed record LogEvent(int Thread, EventKind Kind, string Target, string Site, Choice Choice)
{
    /// <summary>True when the scheduler picked this thread here, so replay has to make the same pick.</summary>
    public bool IsDecision => Choice.Of is not null;
}
