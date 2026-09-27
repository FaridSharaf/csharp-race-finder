namespace RaceFinder.Programs.Buggy;

/// <summary>
/// A timer callback and the main thread both run <c>_count++</c> on a volatile field. The callback runs
/// on its own thread, so the two increments can interleave and one is lost.
/// </summary>
public sealed class TimerRace : IConcurrentProgram
{
    private readonly ManualResetEventSlim _ticked = new();
    private volatile int _count;

    public void Run()
    {
        using var timer = new Timer(_ =>
        {
            _count++;
            _ticked.Set();
        }, null, 0, Timeout.Infinite);

        _count++;
        _ticked.Wait();
        Check.That(_count == 2, $"count is {_count}, expected 2");
    }
}
