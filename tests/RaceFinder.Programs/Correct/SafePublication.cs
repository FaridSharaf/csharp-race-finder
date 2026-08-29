namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>PublishBeforeInit</c>: the value is written before the ready flag.</summary>
public sealed class SafePublication : IConcurrentProgram
{
    private volatile bool _ready;
    private volatile int _value;
    private volatile int _seen = -1;

    public void Run()
    {
        var writer = new Thread(Publish);
        var reader = new Thread(Read);
        writer.Start();
        reader.Start();
        writer.Join();
        reader.Join();
        Check.That(_seen is -1 or 42, $"the reader saw ready with value {_seen}");
        Check.That(_ready && _value == 42, "after the join everything is published");
    }

    private void Publish()
    {
        _value = 42;
        _ready = true;
    }

    private void Read()
    {
        if (_ready)
        {
            _seen = _value;
        }
    }
}
