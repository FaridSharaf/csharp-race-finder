namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// A one-shot timer sets an event at 100 ms; <c>using</c> disposes it through IDisposable. The program
/// also runs outside a run, where clocks can be about 15 ms coarse, so the exact time is checked by the
/// tests, through the virtual clock in the log.
/// </summary>
public sealed class TimerFiresOnce : IConcurrentProgram
{
    public void Run()
    {
        var start = DateTime.UtcNow;
        using var fired = new ManualResetEventSlim();
        using var timer = new Timer(_ => fired.Set(), null, 100, Timeout.Infinite);
        fired.Wait();
        Check.That(DateTime.UtcNow - start > TimeSpan.Zero, $"the timer fired after {DateTime.UtcNow - start}");
    }
}

/// <summary>
/// A periodic timer that is never disposed, firing every 10 ms. By the time the main thread reads the
/// count, at least 35 ms in, the timer has fired at most once per 10 ms; a callback that has fired may not
/// have counted yet. The run ends once the main thread does.
/// </summary>
public sealed class PeriodicTimerCounter : IConcurrentProgram
{
    private readonly object _lock = new();
    private int _count;

    public void Run()
    {
        _ = new Timer(_ =>
        {
            lock (_lock)
            {
                _count++;
            }
        }, null, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10));

        var start = Environment.TickCount64;
        Thread.Sleep(35);
        int count;
        long elapsed;
        lock (_lock)
        {
            count = _count;
            elapsed = Environment.TickCount64 - start;
        }

        Check.That(elapsed >= 35 && count <= elapsed / 10, $"the timer fired {count} times in {elapsed} ms");
    }
}

/// <summary>
/// A timer made stopped, started with Change, and changed again from its own callback: it fires at 50 and
/// 70 ms. With no state given, the callback gets the timer itself.
/// </summary>
public sealed class TimerChanges : IConcurrentProgram
{
    private readonly ManualResetEventSlim _twice = new();
    private Timer? _timer;
    private int _fired;

    public void Run()
    {
        var start = Environment.TickCount64;
        _timer = new Timer(Callback);
        _timer.Change(50, Timeout.Infinite);
        _twice.Wait();
        Check.That(Environment.TickCount64 - start > 0, $"the second firing came at {Environment.TickCount64 - start} ms");
        _timer.Dispose();
    }

    private void Callback(object? state)
    {
        Check.That(ReferenceEquals(state, _timer), "the callback's state is not the timer");
        if (Interlocked.Increment(ref _fired) == 1)
        {
            ((Timer)state!).Change(20, Timeout.Infinite);
        }
        else
        {
            _twice.Set();
        }
    }
}

/// <summary>A timer callback that throws: a failure on the timer's thread.</summary>
public sealed class TimerCallbackThrows : IConcurrentProgram
{
    public void Run()
    {
        using var timer = new Timer(_ => throw new InvalidOperationException("boom in the timer"), null, 5, Timeout.Infinite);
        Thread.Sleep(10);
    }
}

/// <summary>The main thread waits for a timer that was stopped before it fired: a deadlock.</summary>
public sealed class StoppedTimerWait : IConcurrentProgram
{
    public void Run()
    {
        var fired = new ManualResetEventSlim();
        var timer = new Timer(_ => fired.Set(), null, 100, Timeout.Infinite);
        timer.Change(Timeout.Infinite, Timeout.Infinite);
        fired.Wait();
    }
}
