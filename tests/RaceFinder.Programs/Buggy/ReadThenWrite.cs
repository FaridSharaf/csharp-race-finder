namespace RaceFinder.Programs.Buggy;

/// <summary>
/// A lazily built value behind a <see cref="ReaderWriterLockSlim"/>. A reader that finds it missing
/// drops its read lock and takes the write lock, but doesn't look again once it has it, so two readers
/// can both build the value.
/// </summary>
public sealed class ReadThenWrite : IConcurrentProgram
{
    private readonly ReaderWriterLockSlim _lock = new();
    private string? _value;
    private int _builds;

    public void Run()
    {
        var a = new Thread(() => Get());
        var b = new Thread(() => Get());
        a.Start();
        b.Start();
        a.Join();
        b.Join();
        Check.That(_builds == 1, $"the value was built {_builds} times");
    }

    private string Get()
    {
        _lock.EnterReadLock();
        try
        {
            if (_value is { } value)
            {
                return value;
            }
        }
        finally
        {
            _lock.ExitReadLock();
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
}
