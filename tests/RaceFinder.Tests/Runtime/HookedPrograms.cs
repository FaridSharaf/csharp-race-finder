using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

// Programs written the way the rewriter will leave them: every thread operation goes through Hooks.

internal static class H
{
    public static void Lock(object obj, string site, Action body)
    {
        var taken = false;
        try
        {
            Hooks.MonitorEnter(obj, ref taken, site);
            body();
        }
        finally
        {
            if (taken)
            {
                Hooks.MonitorExit(obj, site);
            }
        }
    }

    public static Thread Start(Action body, string site)
    {
        var thread = Hooks.NewThread(() => body(), site);
        Hooks.ThreadStart(thread, site);
        return thread;
    }

    public static void Join(params Thread[] threads)
    {
        foreach (var t in threads)
        {
            Hooks.ThreadJoin(t, "H.Join:1");
        }
    }
}

internal sealed class Empty : IConcurrentProgram
{
    public void Run()
    {
    }
}

internal sealed class LostUpdate : IConcurrentProgram
{
    private volatile int _count;

    public void Run()
    {
        var t1 = H.Start(Increment, "LostUpdate.Run:1");
        var t2 = H.Start(Increment, "LostUpdate.Run:2");
        H.Join(t1, t2);
        Check.That(_count == 2, $"count is {_count}, expected 2");
    }

    private void Increment()
    {
        Hooks.VolatileRead(this, "LostUpdate._count", "LostUpdate.Increment:1");
        var value = _count;
        Hooks.VolatileWrite(this, "LostUpdate._count", "LostUpdate.Increment:2");
        _count = value + 1;
    }
}

internal sealed class LockOrder(bool sameOrder) : IConcurrentProgram
{
    private readonly object _a = new();
    private readonly object _b = new();

    public void Run()
    {
        var t1 = H.Start(() => H.Lock(_a, "Left:1", () => H.Lock(_b, "Left:2", () => { })), "Run:1");
        var t2 = H.Start(
            () =>
            {
                if (sameOrder)
                {
                    H.Lock(_a, "Right:1", () => H.Lock(_b, "Right:2", () => { }));
                }
                else
                {
                    H.Lock(_b, "Right:1", () => H.Lock(_a, "Right:2", () => { }));
                }
            },
            "Run:2");
        H.Join(t1, t2);
    }
}

internal sealed class ThrowingWorker : IConcurrentProgram
{
    public void Run()
    {
        var t = H.Start(() => throw new InvalidOperationException("worker failed"), "Run:1");
        H.Join(t);
    }
}

/// <summary>A one-slot buffer with two producers and two consumers, each moving two items.</summary>
internal sealed class Buffer(bool pulseAll) : IConcurrentProgram
{
    private readonly object _lock = new();
    private bool _full;

    public void Run()
    {
        var threads = new[]
        {
            H.Start(Produce, "Run:1"),
            H.Start(Produce, "Run:2"),
            H.Start(Consume, "Run:3"),
            H.Start(Consume, "Run:4"),
        };
        H.Join(threads);
    }

    private void Produce()
    {
        for (var i = 0; i < 2; i++)
        {
            H.Lock(_lock, "Put:1", () =>
            {
                while (_full)
                {
                    Hooks.MonitorWait(_lock, "Put:2");
                }

                _full = true;
                Notify("Put:3");
            });
        }
    }

    private void Consume()
    {
        for (var i = 0; i < 2; i++)
        {
            H.Lock(_lock, "Take:1", () =>
            {
                while (!_full)
                {
                    Hooks.MonitorWait(_lock, "Take:2");
                }

                _full = false;
                Notify("Take:3");
            });
        }
    }

    private void Notify(string site)
    {
        if (pulseAll)
        {
            Hooks.MonitorPulseAll(_lock, site);
        }
        else
        {
            Hooks.MonitorPulse(_lock, site);
        }
    }
}

internal sealed class SpinForever : IConcurrentProgram
{
    private volatile bool _stop = false;

    public void Run()
    {
        while (true)
        {
            Hooks.VolatileRead(this, "SpinForever._stop", "Run:1");
            if (_stop)
            {
                return;
            }
        }
    }
}

internal sealed class BlocksOnRealEvent(ManualResetEventSlim gate) : IConcurrentProgram
{
    public void Run()
    {
        var t = H.Start(() => gate.Wait(), "Run:1");
        H.Join(t);
    }
}

internal sealed class UsesThreadPool : IConcurrentProgram
{
    public void Run()
    {
        using var done = new ManualResetEventSlim();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Hooks.Atomic("UsesThreadPool._n", "Work:1");
            done.Set();
        });
        done.Wait();
    }
}

internal sealed class WaitWithoutLock : IConcurrentProgram
{
    public void Run() => Hooks.MonitorWait(new object(), "Run:1");
}

internal sealed class TimedJoin : IConcurrentProgram
{
    public bool Joined { get; private set; }

    public void Run()
    {
        var t = H.Start(() => { }, "Run:1");
        Joined = Hooks.ThreadJoin(t, 0, "Run:2");
        H.Join(t);
    }
}

internal sealed class TimedWait : IConcurrentProgram
{
    private readonly object _lock = new();

    public void Run() => H.Lock(_lock, "Run:1", () => Check.That(!Hooks.MonitorWait(_lock, 50, "Run:2"), "nobody pulses, so the wait times out"));
}

internal sealed class TryEnterBusy : IConcurrentProgram
{
    private readonly object _lock = new();

    public bool GotIt { get; private set; }

    public void Run()
    {
        // The read inside the lock is a scheduling point, so T0 can try while T1 holds it.
        var t = H.Start(() => H.Lock(_lock, "Hold:1", () => Hooks.VolatileRead(null, "TryEnterBusy._x", "Hold:2")), "Run:1");
        if (Hooks.MonitorTryEnter(_lock, "Run:2"))
        {
            GotIt = true;
            Hooks.MonitorExit(_lock, "Run:3");
        }

        H.Join(t);
    }
}

internal sealed class ThrowInsideLock : IConcurrentProgram
{
    private readonly object _lock = new();

    public void Run()
    {
        try
        {
            H.Lock(_lock, "Run:1", () => H.Lock(_lock, "Run:2", () => throw new FormatException()));
        }
        catch (FormatException)
        {
        }

        var t = H.Start(() => H.Lock(_lock, "Other:1", () => { }), "Run:3");
        H.Join(t);
        Check.That(!Monitor.IsEntered(_lock), "the lock should have been released");
    }
}

/// <summary>Keeps every real thread it starts, so a test can check they all ended.</summary>
internal sealed class Deadlocks(List<Thread> threads) : IConcurrentProgram
{
    private readonly object _a = new();
    private readonly object _b = new();

    public void Run()
    {
        threads.Add(Thread.CurrentThread);
        threads.Add(H.Start(() => H.Lock(_a, "L:1", () => H.Lock(_b, "L:2", () => { })), "Run:1"));
        threads.Add(H.Start(() => H.Lock(_b, "R:1", () => H.Lock(_a, "R:2", () => { })), "Run:2"));
        H.Join(threads[1], threads[2]);
    }
}
