namespace RaceFinder.Programs.Buggy;

/// <summary>
/// The writer sets the ready flag before the value. A reader that sees the flag between the two
/// writes reads a value that isn't there yet.
/// </summary>
public sealed class PublishBeforeInit : IConcurrentProgram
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
    }

    private void Publish()
    {
        _ready = true;
        _value = 42;
    }

    private void Read()
    {
        if (_ready)
        {
            _seen = _value;
        }
    }
}
