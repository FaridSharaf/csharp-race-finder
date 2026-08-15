using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>
/// The scheduler's view of one managed thread. Ids are given out in start order, so a run that
/// follows the same schedule always gets the same ids, unlike <see cref="Environment.CurrentManagedThreadId"/>.
/// </summary>
public sealed class ManagedThread
{
    internal ManagedThread(int id) => Id = id;

    /// <summary>0 for T0, 1 for T1, and so on.</summary>
    public int Id { get; }

    public string Name => LogText.ThreadName(Id);

    /// <summary>
    /// What the thread is paused at, waiting for its turn. Null while it runs, and after it ends.
    /// </summary>
    public Operation? Pending { get; internal set; }

    public bool Ended { get; internal set; }

    public bool IsPaused => Pending is not null;

    public override string ToString() => Name;
}
