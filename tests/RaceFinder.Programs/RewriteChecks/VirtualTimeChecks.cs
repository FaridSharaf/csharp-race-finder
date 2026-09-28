namespace RaceFinder.Programs.RewriteChecks;

/// <summary>A minute-long sleep: on the virtual clock it takes no real time.</summary>
public sealed class LongSleep : IConcurrentProgram
{
    public void Run()
    {
        var start = DateTime.UtcNow;
        Thread.Sleep(60_000);
        Check.That(DateTime.UtcNow - start == TimeSpan.FromMinutes(1), $"the clock moved {DateTime.UtcNow - start}");
    }
}

/// <summary>
/// Three sleepers. Each reads the clock as soon as it wakes, which is no scheduling point, so it sees
/// exactly its own deadline: a sleep never ends early or late on the virtual clock.
/// </summary>
public sealed class SleepDeadlines : IConcurrentProgram
{
    public void Run()
    {
        var threads = new[] { 30, 10, 20 }.Select(ms => Threads.Start(() =>
        {
            var start = Environment.TickCount64;
            Thread.Sleep(ms);
            var woke = Environment.TickCount64;
            Check.That(woke - start == ms, $"a {ms} ms sleep woke after {woke - start} ms");
        })).ToArray();
        Threads.Join(threads);
    }
}

/// <summary>A worker sleeps forever and the main thread joins it: a deadlock with no cycle.</summary>
public sealed class SleepForever : IConcurrentProgram
{
    public void Run()
    {
        var worker = Threads.Start(() => Thread.Sleep(Timeout.Infinite));
        Threads.Join(worker);
    }
}
