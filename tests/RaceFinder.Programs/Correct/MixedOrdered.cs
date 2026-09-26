namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>MixedDeadlock</c>: both paths take the cache lock first, then the connection.</summary>
public sealed class MixedOrdered : IConcurrentProgram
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
        lock (_cacheLock)
        {
            _connection.Wait();
            try
            {
                _stored = 7;
                _cached = 7;
            }
            finally
            {
                _connection.Release();
            }
        }
    }
}
