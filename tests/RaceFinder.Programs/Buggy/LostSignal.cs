namespace RaceFinder.Programs.Buggy;

/// <summary>
/// Two producers each signal a <see cref="ManualResetEventSlim"/>; the consumer waits, resets it and
/// counts one item, twice. If both producers set the event before the consumer resets it, one signal is
/// wiped and the consumer waits forever for it.
/// </summary>
public sealed class LostSignal : IConcurrentProgram
{
    private readonly ManualResetEventSlim _ready = new();
    private int _taken;

    public void Run()
    {
        var consumer = new Thread(Consume);
        var a = new Thread(() => _ready.Set());
        var b = new Thread(() => _ready.Set());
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
            _ready.Reset();
            Interlocked.Increment(ref _taken);
        }
    }
}
