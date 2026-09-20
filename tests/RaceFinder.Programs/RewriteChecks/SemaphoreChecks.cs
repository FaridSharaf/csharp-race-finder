namespace RaceFinder.Programs.RewriteChecks;

/// <summary>A semaphore with one permit used as a lock: correct under every order.</summary>
public sealed class SemaphoreCounter : IConcurrentProgram
{
    private readonly SemaphoreSlim _gate = new(1, 1);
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
        _gate.Wait();
        try
        {
            var value = _count;
            _count = value + 1;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>A semaphore that starts empty: the main thread waits until two workers each release a permit.</summary>
public sealed class SemaphoreSignal : IConcurrentProgram
{
    private readonly SemaphoreSlim _done = new(0);
    private int _finished;

    public void Run()
    {
        Threads.Start(Work);
        Threads.Start(Work);
        _done.Wait();
        _done.Wait();
        Check.That(Volatile.Read(ref _finished) == 2, $"{_finished} workers finished, expected 2");
        Check.That(!_done.Wait(0), "a third permit was there");
    }

    private void Work()
    {
        Interlocked.Increment(ref _finished);
        _done.Release();
    }
}

/// <summary>A timed semaphore wait that gives up on the virtual clock: sometimes the worker is too late.</summary>
public sealed class SemaphoreTimeout : IConcurrentProgram
{
    private readonly SemaphoreSlim _ready = new(0);

    public void Run()
    {
        var worker = Threads.Start(() => _ready.Release());
        var got = _ready.Wait(TimeSpan.FromMilliseconds(100));
        Threads.Join(worker);
        Check.That(got, "the wait timed out");
    }
}
