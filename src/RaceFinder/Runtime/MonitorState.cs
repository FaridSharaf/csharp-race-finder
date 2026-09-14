namespace RaceFinder.Runtime;

/// <summary>
/// The scheduler's model of one object's monitor: who owns it, how many times they entered it,
/// and which threads are waiting on it. The real monitor is still used; this model is what
/// decides when a thread may go ahead, so the real <c>Monitor.Enter</c> never blocks.
/// A <c>System.Threading.Lock</c> is modeled the same way, without the wait queue.
/// </summary>
public sealed class MonitorState : ResourceState
{
    private readonly List<Waiter> _waiters = [];

    internal MonitorState(int id)
        : base(id)
    {
    }

    public ManagedThread? Owner { get; private set; }

    /// <summary>How many times <see cref="Owner"/> has entered without exiting.</summary>
    public int Count { get; private set; }

    public bool IsFree => Owner is null;

    /// <summary>Threads inside <c>Monitor.Wait</c> on this object, in the order they started waiting.</summary>
    public IEnumerable<ManagedThread> Waiting => _waiters.Select(w => w.Thread);

    /// <summary>Waiting threads that have not been pulsed yet, in the order they started waiting.</summary>
    public IReadOnlyList<ManagedThread> Unpulsed => _waiters.Where(w => !w.Pulsed).Select(w => w.Thread).ToList();

    /// <summary>Where <see cref="Owner"/> entered the monitor first, or took it back after waiting.</summary>
    public string? OwnerSite { get; private set; }

    public bool IsFreeFor(ManagedThread thread) => Owner is null || Owner == thread;

    public override string? HeldSince(ManagedThread thread) => Owner == thread ? OwnerSite : null;

    public bool IsPulsed(ManagedThread thread) => Find(thread).Pulsed;

    internal void Enter(ManagedThread thread, string site)
    {
        if (!IsFreeFor(thread))
        {
            throw new InvalidOperationException($"{thread} cannot enter {Name}: it is owned by {Owner}");
        }

        if (Count == 0)
        {
            OwnerSite = site;
        }

        Owner = thread;
        Count++;
    }

    internal void Exit(ManagedThread thread)
    {
        RequireOwner(thread, "exit");
        if (--Count == 0)
        {
            Owner = null;
            OwnerSite = null;
        }
    }

    /// <summary>Releases the monitor completely and puts the thread in the wait queue.</summary>
    internal void Wait(ManagedThread thread)
    {
        RequireOwner(thread, "wait on");
        _waiters.Add(new Waiter(thread, Count));
        Owner = null;
        OwnerSite = null;
        Count = 0;
    }

    internal void Pulse(ManagedThread waiter) => Find(waiter).Pulsed = true;

    /// <summary>
    /// Takes the thread out of the wait queue and gives it the monitor back with its old count.
    /// Returns true if it was pulsed, false if its timeout ran out first.
    /// </summary>
    internal bool Wake(ManagedThread thread, string site)
    {
        if (!IsFree)
        {
            throw new InvalidOperationException($"{thread} cannot wake on {Name}: it is owned by {Owner}");
        }

        var waiter = Find(thread);
        _waiters.Remove(waiter);
        Owner = thread;
        OwnerSite = site;
        Count = waiter.SavedCount;
        return waiter.Pulsed;
    }

    private void RequireOwner(ManagedThread thread, string what)
    {
        if (Owner != thread)
        {
            throw new InvalidOperationException($"{thread} cannot {what} {Name}: it is owned by {Owner?.Name ?? "nobody"}");
        }
    }

    private Waiter Find(ManagedThread thread) =>
        _waiters.Find(w => w.Thread == thread) ?? throw new InvalidOperationException($"{thread} is not waiting on {Name}");

    private sealed class Waiter(ManagedThread thread, int savedCount)
    {
        public ManagedThread Thread { get; } = thread;

        public int SavedCount { get; } = savedCount;

        public bool Pulsed { get; set; }
    }
}
