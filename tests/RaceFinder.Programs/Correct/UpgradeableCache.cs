namespace RaceFinder.Programs.Correct;

/// <summary>
/// The fixed <c>ReadThenWrite</c>: the check and the build happen under one upgradeable read lock,
/// which only one thread at a time can hold, so the value is built once.
/// </summary>
public sealed class UpgradeableCache : IConcurrentProgram
{
    private readonly ReaderWriterLockSlim _lock = new();
    private string? _value;
    private int _builds;

    public void Run()
    {
        var a = new Thread(() => Get());
        var b = new Thread(() => Get());
        var c = new Thread(() => Peek());
        a.Start();
        b.Start();
        c.Start();
        a.Join();
        b.Join();
        c.Join();
        Check.That(_builds == 1, $"the value was built {_builds} times");
    }

    private string Get()
    {
        _lock.EnterUpgradeableReadLock();
        try
        {
            if (_value is { } value)
            {
                return value;
            }

            _lock.EnterWriteLock();
            try
            {
                _builds++;
                _value = "built";
                return _value;
            }
            finally
            {
                _lock.ExitWriteLock();
            }
        }
        finally
        {
            _lock.ExitUpgradeableReadLock();
        }
    }

    /// <summary>A plain reader, which may run alongside the upgradeable one.</summary>
    private void Peek()
    {
        _lock.EnterReadLock();
        try
        {
            Check.That(_value is null or "built", $"the reader saw {_value}");
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }
}
