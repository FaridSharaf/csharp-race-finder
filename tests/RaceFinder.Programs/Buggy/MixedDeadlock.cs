namespace RaceFinder.Programs.Buggy;

/// <summary>
/// A cache guarded by a <c>lock</c> and a connection guarded by a <see cref="SemaphoreSlim"/> with one
/// permit. The refresher holds the lock and waits for the connection; the writer holds the connection
/// and wants the lock to note what it wrote.
/// </summary>
public sealed class MixedDeadlock : IConcurrentProgram
{
    private readonly object _cacheLock = new();
    private readonly SemaphoreSlim _connection = new(1, 1);
    private int _cached;
    private int _stored;

    public void Run()
    {
        var refresher = new Thread(Refresh);
        var writer = new Thread(Write);
        refresher.Start();
        writer.Start();
        refresher.Join();
        writer.Join();
        Check.That(_cached == _stored, $"the cache has {_cached}, the store {_stored}");
    }

    private void Refresh()
    {
        lock (_cacheLock)
        {
            _connection.Wait();
            try
            {
                _cached = _stored;
            }
            finally
            {
                _connection.Release();
            }
        }
    }

    private void Write()
    {
        _connection.Wait();
        try
        {
            _stored = 7;
            lock (_cacheLock)
            {
                _cached = 7;
            }
        }
        finally
        {
            _connection.Release();
        }
    }
}
