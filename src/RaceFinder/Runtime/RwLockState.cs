namespace RaceFinder.Runtime;

/// <summary>The three ways into a <c>ReaderWriterLockSlim</c>.</summary>
public enum RwMode
{
    Read,
    Upgradeable,
    Write,
}

/// <summary>
/// The scheduler's model of a <c>ReaderWriterLockSlim</c>: its readers, its upgradeable holder and its
/// writer, each with a count for recursive entries.
/// </summary>
/// <remarks>
/// A thread that already holds a mode may always try to enter it again. Whether that is allowed is
/// the real lock's business: under <c>LockRecursionPolicy.NoRecursion</c> the real call throws
/// <c>LockRecursionException</c>, and the model is only updated once the real call has returned.
/// </remarks>
public sealed class RwLockState : ResourceState
{
    private readonly SortedDictionary<int, (ManagedThread Thread, int Count)> _readers = [];
    private readonly Dictionary<(int Thread, RwMode Mode), string> _since = [];
    private int _writeCount;
    private int _upgradeCount;

    internal RwLockState(int id)
        : base(id)
    {
    }

    public ManagedThread? Writer { get; private set; }

    public ManagedThread? Upgradeable { get; private set; }

    /// <summary>Threads holding the read lock, in id order.</summary>
    public IReadOnlyList<ManagedThread> Readers => _readers.Values.Select(r => r.Thread).ToList();

    /// <summary>Where the thread took the strongest mode it holds: write, then upgradeable, then read.</summary>
    public override string? HeldSince(ManagedThread thread) =>
        new[] { RwMode.Write, RwMode.Upgradeable, RwMode.Read }
            .Select(mode => _since.GetValueOrDefault((thread.Id, mode)))
            .FirstOrDefault(site => site is not null);

    public bool Holds(ManagedThread thread, RwMode mode) => mode switch
    {
        RwMode.Read => _readers.ContainsKey(thread.Id),
        RwMode.Upgradeable => Upgradeable == thread,
        RwMode.Write => Writer == thread,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>
    /// Whether the lock lets <paramref name="thread"/> in. <paramref name="writerWaiting"/> says
    /// whether another thread is blocked trying to enter write mode: like the real lock, new readers
    /// and upgradeable readers then wait behind it.
    /// </summary>
    public bool Allows(ManagedThread thread, RwMode mode, bool writerWaiting)
    {
        if (Holds(thread, mode) || Writer == thread)
        {
            return true;
        }

        return mode switch
        {
            RwMode.Read => Writer is null && !writerWaiting,
            RwMode.Upgradeable => Writer is null && Upgradeable is null && !writerWaiting,
            RwMode.Write => Writer is null
                && (Upgradeable is null || Upgradeable == thread)
                && _readers.Keys.All(id => id == thread.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
    }

    internal void Enter(ManagedThread thread, RwMode mode, string site)
    {
        _since.TryAdd((thread.Id, mode), site);
        switch (mode)
        {
            case RwMode.Read:
                var count = _readers.TryGetValue(thread.Id, out var r) ? r.Count : 0;
                _readers[thread.Id] = (thread, count + 1);
                break;
            case RwMode.Upgradeable:
                Upgradeable = thread;
                _upgradeCount++;
                break;
            case RwMode.Write:
                Writer = thread;
                _writeCount++;
                break;
        }
    }

    internal void Exit(ManagedThread thread, RwMode mode)
    {
        if (!Holds(thread, mode))
        {
            throw new InvalidOperationException($"{thread} cannot exit {mode} mode of {Name}: it does not hold it");
        }

        switch (mode)
        {
            case RwMode.Read:
                var count = _readers[thread.Id].Count - 1;
                if (count == 0)
                {
                    _readers.Remove(thread.Id);
                    _since.Remove((thread.Id, RwMode.Read));
                }
                else
                {
                    _readers[thread.Id] = (thread, count);
                }

                break;
            case RwMode.Upgradeable:
                if (--_upgradeCount == 0)
                {
                    Upgradeable = null;
                    _since.Remove((thread.Id, RwMode.Upgradeable));
                }

                break;
            case RwMode.Write:
                if (--_writeCount == 0)
                {
                    Writer = null;
                    _since.Remove((thread.Id, RwMode.Write));
                }

                break;
        }
    }
}
