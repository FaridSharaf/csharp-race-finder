using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>
/// Makes the scheduling decisions of one run.
/// </summary>
public interface IStrategy
{
    /// <summary>Picks the thread that runs next. <paramref name="enabled"/> is sorted by thread id and never empty.</summary>
    ManagedThread PickThread(IReadOnlyList<ManagedThread> enabled);

    /// <summary>Picks which waiting thread a pulse wakes. <paramref name="waiters"/> is in the order they started waiting, with at least two entries.</summary>
    ManagedThread PickWaiter(IReadOnlyList<ManagedThread> waiters);

    /// <summary>Called with every event of the run, in order, right after it is logged.</summary>
    void Recorded(LogEvent e)
    {
    }
}
