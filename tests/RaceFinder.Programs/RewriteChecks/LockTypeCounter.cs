namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// <c>lock</c> on a <see cref="Lock"/> (EnterScope and Scope.Dispose), plus Enter/Exit and TryEnter:
/// correct under every order. The yields inside give TryEnter a chance to find the lock taken.
/// </summary>
public sealed class LockTypeCounter : IConcurrentProgram
{
    private readonly Lock _lock = new();
    private int _count;
    private int _tried;

    public void Run()
    {
        var a = Threads.Start(Scoped);
        var b = Threads.Start(Explicit);
        var c = Threads.Start(Tried);
        Threads.Join(a, b, c);
        Check.That(_count == 2 + _tried, $"count is {_count}, expected {2 + _tried}");
    }

    private void Scoped()
    {
        lock (_lock)
        {
            var value = _count;
            Thread.Yield();
            _count = value + 1;
        }
    }

    private void Explicit()
    {
        _lock.Enter();
        try
        {
            var value = _count;
            Thread.Yield();
            _count = value + 1;
        }
        finally
        {
            _lock.Exit();
        }
    }

    private void Tried()
    {
        if (_lock.TryEnter())
        {
            try
            {
                _tried = 1;
                _count++;
            }
            finally
            {
                _lock.Exit();
            }
        }
    }
}

/// <summary>The read and the write in two <c>lock</c> blocks on a <see cref="Lock"/>: an update can be lost.</summary>
public sealed class SplitLockTypeCounter : IConcurrentProgram
{
    private readonly Lock _lock = new();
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
        int value;
        lock (_lock)
        {
            value = _count;
        }

        lock (_lock)
        {
            _count = value + 1;
        }
    }
}
