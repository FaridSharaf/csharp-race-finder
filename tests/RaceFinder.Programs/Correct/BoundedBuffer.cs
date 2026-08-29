namespace RaceFinder.Programs.Correct;

/// <summary>
/// The fixed <c>PulseWrongThread</c>: <c>Monitor.PulseAll</c> wakes every waiter, so whoever can go
/// on always gets the chance.
/// </summary>
public sealed class BoundedBuffer : IConcurrentProgram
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
                Monitor.PulseAll(_lock);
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
                Monitor.PulseAll(_lock);
            }
        }
    }
}
