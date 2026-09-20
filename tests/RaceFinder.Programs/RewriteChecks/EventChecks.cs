namespace RaceFinder.Programs.RewriteChecks;

/// <summary>The worker writes, then sets the event; the main thread waits for it: correct under every order.</summary>
public sealed class EventHandshake : IConcurrentProgram
{
    private readonly ManualResetEventSlim _ready = new();
    private int _value;

    public void Run()
    {
        var worker = Threads.Start(() =>
        {
            _value = 42;
            _ready.Set();
        });
        _ready.Wait();
        Check.That(_value == 42, $"value is {_value}, expected 42");
        _ready.Reset();
        Check.That(!_ready.Wait(0), "the event is still set after Reset");
        Threads.Join(worker);
    }
}

/// <summary>A timed event wait whose result is ignored: when it times out, the value isn't there yet.</summary>
public sealed class EventTimeoutIgnored : IConcurrentProgram
{
    private readonly ManualResetEventSlim _ready = new();
    private volatile int _value;

    public void Run()
    {
        var worker = Threads.Start(() =>
        {
            _value = 42;
            _ready.Set();
        });
        _ready.Wait(50);
        Check.That(_value == 42, $"value is {_value}, expected 42");
        Threads.Join(worker);
    }
}
