namespace RaceFinder.Programs.Buggy;

/// <summary>
/// A one-slot buffer with two producers and two consumers. The loops re-check their condition, but
/// <c>Monitor.Pulse</c> wakes only one waiter: a consumer can wake the other consumer instead of the
/// waiting producer, and then every thread waits.
/// </summary>
public sealed class PulseWrongThread : IConcurrentProgram
{
    private const int ItemsEach = 2;
    private readonly object _lock = new();
    private bool _full;
    private int _taken;

    public void Run()
    {
        Thread[] threads = [new(Produce), new(Produce), new(Consume), new(Consume)];
        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        Check.That(_taken == 2 * ItemsEach, $"taken is {_taken}");
    }

    private void Produce()
    {
        for (var i = 0; i < ItemsEach; i++)
        {
            lock (_lock)
            {
                while (_full)
                {
                    Monitor.Wait(_lock);
                }

                _full = true;
                Monitor.Pulse(_lock);
            }
        }
    }

    private void Consume()
    {
        for (var i = 0; i < ItemsEach; i++)
        {
            lock (_lock)
            {
                while (!_full)
                {
                    Monitor.Wait(_lock);
                }

                _full = false;
                _taken++;
                Monitor.Pulse(_lock);
            }
        }
    }
}
