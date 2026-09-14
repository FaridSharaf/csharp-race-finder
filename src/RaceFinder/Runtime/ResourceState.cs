namespace RaceFinder.Runtime;

/// <summary>
/// The scheduler's model of one synchronization object: a monitor, a <c>Lock</c>, a semaphore, a
/// reader/writer lock or an event. The real object is still used; the model decides when a thread may
/// go ahead, so the real call never blocks.
/// </summary>
public abstract class ResourceState
{
    private protected ResourceState(int id) => Id = id;

    /// <summary>The object id, numbered by first use in the run.</summary>
    public int Id { get; }

    public string Name => Operation.ObjectName(Id);

    /// <summary>
    /// Where <paramref name="thread"/> took the hold it has on this object, for deadlock reports, or
    /// null if it holds nothing here.
    /// </summary>
    public abstract string? HeldSince(ManagedThread thread);

    public override string ToString() => Name;
}
