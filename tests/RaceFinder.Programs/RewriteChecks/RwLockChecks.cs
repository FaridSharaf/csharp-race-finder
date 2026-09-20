namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Writers in the write lock, a reader in read mode and one that upgrades: correct under every order.</summary>
public sealed class RwLockCounter : IConcurrentProgram
{
    private readonly ReaderWriterLockSlim _lock = new();
    private int _count;
    private int _seen = -1;

    public void Run()
    {
        var a = Threads.Start(Write);
        var b = Threads.Start(Upgrade);
        var c = Threads.Start(Read);
        Threads.Join(a, b, c);
        Check.That(_count == 2, $"count is {_count}, expected 2");
        Check.That(_seen is >= 0 and <= 2, $"the reader saw {_seen}");
    }

    private void Write()
    {
        _lock.EnterWriteLock();
        try
        {
            var value = _count;
            _count = value + 1;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    private void Upgrade()
    {
        _lock.EnterUpgradeableReadLock();
        try
        {
            var value = _count;
            if (_lock.TryEnterWriteLock(Timeout.Infinite))
            {
                _count = value + 1;
                _lock.ExitWriteLock();
            }
        }
        finally
        {
            _lock.ExitUpgradeableReadLock();
        }
    }

    private void Read()
    {
        _lock.EnterReadLock();
        try
        {
            _seen = _count;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }
}

/// <summary>The read in read mode and the write in write mode, apart: an update can be lost.</summary>
public sealed class RwLockLostUpdate : IConcurrentProgram
{
    private readonly ReaderWriterLockSlim _lock = new();
    private int _count;

    public void Run()
    {
        var a = Threads.Start(Increment);
        var b = Threads.Start(Increment);
        Threads.Join(a, b);
        Check.That(_count == 2, $"count is {_count}, expected 2");
    }

    private void Increment()
    {
        _lock.EnterReadLock();
        var value = _count;
        _lock.ExitReadLock();

        _lock.EnterWriteLock();
        _count = value + 1;
        _lock.ExitWriteLock();
    }
}
