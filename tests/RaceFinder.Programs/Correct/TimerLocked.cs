namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>TimerRace</c>: the callback and the main thread increment under one lock.</summary>
public sealed class TimerLocked : IConcurrentProgram
{
    private readonly object _lock = new();
    private readonly ManualResetEventSlim _ticked = new();
    private int _count;

    public void Run()
    {
        using var timer = new Timer(_ =>
        {
            Increment();
            _ticked.Set();
        }, null, 0, Timeout.Infinite);

        Increment();
        _ticked.Wait();
        lock (_lock)
        {
            Check.That(_count == 2, $"count is {_count}, expected 2");
        }
    }

    private void Increment()
    {
        lock (_lock)
        {
            var value = _count;
            _count = value + 1;
        }
    }
}
