using System.Diagnostics;

namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// Sleeps on the virtual clock: no run takes real time, and every clock moves by the same amount. That is
/// 1000 ms, or up to 1300 ms when the main thread's sleep ends before the worker has begun its own.
/// </summary>
public sealed class VirtualSleeps : IConcurrentProgram
{
    public void Run()
    {
        var start = DateTime.UtcNow;
        var offsetStart = DateTimeOffset.UtcNow;
        var ticks = Environment.TickCount64;
        var timestamp = Stopwatch.GetTimestamp();
        var watch = Stopwatch.StartNew();

        var worker = Threads.Start(() => Thread.Sleep(300));
        Thread.Sleep(TimeSpan.FromMilliseconds(1000));
        Threads.Join(worker);
        watch.Stop();

        var elapsed = DateTime.UtcNow - start;
        Check.That(elapsed >= TimeSpan.FromSeconds(1) && elapsed <= TimeSpan.FromSeconds(1.3), $"DateTime.UtcNow moved {elapsed}");
        Check.That(DateTimeOffset.UtcNow - offsetStart == elapsed, $"DateTimeOffset.UtcNow moved {DateTimeOffset.UtcNow - offsetStart}");
        Check.That(Environment.TickCount64 - ticks == (long)elapsed.TotalMilliseconds, $"TickCount64 moved {Environment.TickCount64 - ticks}");
        Check.That(Stopwatch.GetElapsedTime(timestamp) == elapsed, $"the timestamps are {Stopwatch.GetElapsedTime(timestamp)} apart");
        Check.That(watch.Elapsed == elapsed && !watch.IsRunning, $"the stopwatch says {watch.Elapsed}");
    }
}

/// <summary>Spins with Thread.Yield until a flag is set; every yield is a chance for the setter to run.</summary>
public sealed class YieldSpin : IConcurrentProgram
{
    private volatile bool _flag;

    public void Run()
    {
        var setter = Threads.Start(() => _flag = true);
        while (!_flag)
        {
            Thread.Yield();
        }

        Threads.Join(setter);
    }
}

/// <summary>Calls SemaphoreSlim.WaitAsync, which the race finder can't control yet.</summary>
public sealed class UsesWaitAsync : IConcurrentProgram
{
    private readonly SemaphoreSlim _gate = new(1);

    public void Run()
    {
        _ = _gate.WaitAsync();
    }
}
