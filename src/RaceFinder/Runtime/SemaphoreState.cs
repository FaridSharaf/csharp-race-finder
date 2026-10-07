namespace RaceFinder.Runtime;

/// <summary>
/// The scheduler's model of a <c>SemaphoreSlim</c>: its count, and how many permits each thread has
/// taken and not given back. A semaphore has no owner; the permits a thread holds are only a hint,
/// used to name a lock cycle in deadlock reports. They are exact when the semaphore is used as a mutex.
/// </summary>
public sealed class SemaphoreState : ResourceState
{
    private readonly SortedDictionary<int, (ManagedThread Thread, int Permits)> _held = [];
    private readonly Dictionary<int, string> _since = [];
    private readonly List<AsyncWaiter> _asyncWaiters = [];

    internal SemaphoreState(int id, int count)
        : base(id)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        Count = count;
    }

    public int Count { get; private set; }

    /// <summary>Threads holding permits, in id order.</summary>
    public IReadOnlyList<ManagedThread> Holders => _held.Values.Select(h => h.Thread).ToList();

    /// <summary>The <c>WaitAsync</c> calls waiting for a permit, oldest first.</summary>
    public IReadOnlyList<AsyncWaiter> AsyncWaiters => _asyncWaiters;

    public int PermitsOf(ManagedThread thread) => _held.TryGetValue(thread.Id, out var h) ? h.Permits : 0;

    /// <summary>Where the thread took the first of the permits it still holds.</summary>
    public override string? HeldSince(ManagedThread thread) => _since.GetValueOrDefault(thread.Id);

    internal void Enqueue(AsyncWaiter waiter) => _asyncWaiters.Add(waiter);

    /// <summary>Takes a waiter off the queue when its timeout ran out; false if it already got a permit.</summary>
    internal bool Remove(object token) => _asyncWaiters.RemoveAll(w => w.Token == token) > 0;

    /// <summary>
    /// Hands free permits to async waiters, oldest first, after keeping one for each of the
    /// <paramref name="blockedThreads"/>: the real semaphore lets waiting threads go first.
    /// </summary>
    internal IReadOnlyList<AsyncWaiter> ServeAsyncWaiters(int blockedThreads)
    {
        var served = _asyncWaiters.Take(Math.Max(0, Math.Min(Count - blockedThreads, _asyncWaiters.Count))).ToList();
        _asyncWaiters.RemoveRange(0, served.Count);
        foreach (var waiter in served)
        {
            Take(waiter.Thread, waiter.Site);
        }

        return served;
    }

    internal void Take(ManagedThread thread, string site)
    {
        if (Count == 0)
        {
            throw new InvalidOperationException($"{thread} cannot take a permit of {Name}: the count is 0");
        }

        Count--;
        _since.TryAdd(thread.Id, site);
        _held[thread.Id] = (thread, PermitsOf(thread) + 1);
    }

    /// <summary>
    /// Gives back <paramref name="permits"/> permits. They come off the releasing thread's own permits
    /// first, then off other holders in id order; a release by a thread that never waited is allowed.
    /// </summary>
    internal void Release(ManagedThread thread, int permits)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(permits);
        Count += permits;
        var left = Drop(thread, permits);
        foreach (var other in Holders)
        {
            left = left > 0 ? Drop(other, left) : 0;
        }
    }

    private int Drop(ManagedThread thread, int permits)
    {
        var held = PermitsOf(thread);
        var dropped = Math.Min(held, permits);
        if (held - dropped == 0)
        {
            _held.Remove(thread.Id);
            _since.Remove(thread.Id);
        }
        else
        {
            _held[thread.Id] = (thread, held - dropped);
        }

        return permits - dropped;
    }
}
