namespace RaceFinder.Log;

/// <summary>
/// The scheduling decision attached to an event, written in the log's last column.
/// </summary>
/// <param name="Of">
/// On a scheduling point, how many threads were enabled when this one was picked.
/// Null for events that are not decisions, such as <c>MEXIT</c> or <c>END</c>.
/// </param>
/// <param name="Busy">A <c>TryEnter</c> that returned false because another thread owned the monitor.</param>
/// <param name="Timeout">A <c>WAKE</c> or <c>JOIN</c> that returned because its timeout ran out.</param>
/// <param name="Wakes">For a pulse with several waiters, the thread the pulse chose to wake.</param>
/// <param name="Clock">
/// The virtual time in milliseconds, when this pick moved the clock forward (version 2 logs only).
/// </param>
public sealed record Choice(int? Of = null, bool Busy = false, bool Timeout = false, int? Wakes = null, long? Clock = null)
{
    public static Choice Picked(int of) => new(Of: of);

    public bool IsEmpty => Of is null && !Busy && !Timeout && Wakes is null && Clock is null;
}
