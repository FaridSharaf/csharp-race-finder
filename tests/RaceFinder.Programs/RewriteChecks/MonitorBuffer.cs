namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// A one-slot buffer with two producers and two consumers, each moving two items, using the real
/// <c>Monitor.Wait</c> and <c>Pulse</c> or <c>PulseAll</c>. With <c>Pulse</c> a consumer can wake the
/// other consumer instead of the waiting producer, and every thread ends up waiting.
/// </summary>
public sealed class MonitorBuffer(bool pulseAll) : IConcurrentProgram
{
    private readonly object _lock = new();
    private bool _full;

    public void Run()
    {
        var threads = new[] { Threads.Start(Produce), Threads.Start(Produce), Threads.Start(Consume), Threads.Start(Consume) };
        Threads.Join(threads);
    }

    private void Produce()
    {
        for (var i = 0; i < 2; i++)
        {
            lock (_lock)
            {
                while (_full)
                {
                    Monitor.Wait(_lock);
                }

                _full = true;
                Notify();
            }
        }
    }

    private void Consume()
    {
        for (var i = 0; i < 2; i++)
        {
            lock (_lock)
            {
                while (!_full)
                {
                    Monitor.Wait(_lock);
                }

                _full = false;
                Notify();
            }
        }
    }

    private void Notify()
    {
        if (pulseAll)
        {
            Monitor.PulseAll(_lock);
        }
        else
        {
            Monitor.Pulse(_lock);
        }
    }
}
