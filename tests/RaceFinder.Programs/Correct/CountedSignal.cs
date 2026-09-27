namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>LostSignal</c>: a <see cref="SemaphoreSlim"/> counts the signals, so none is wiped.</summary>
public sealed class CountedSignal : IConcurrentProgram
{
    private readonly SemaphoreSlim _ready = new(0);
    private int _taken;

    public void Run()
    {
        var consumer = new Thread(Consume);
        var a = new Thread(() => _ready.Release());
        var b = new Thread(() => _ready.Release());
        consumer.Start();
        a.Start();
        b.Start();
        consumer.Join();
        a.Join();
        b.Join();
        Check.That(_taken == 2, $"took {_taken} items, expected 2");
    }

    private void Consume()
    {
        for (var i = 0; i < 2; i++)
        {
            _ready.Wait();
            Interlocked.Increment(ref _taken);
        }
    }
}
