namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// <c>_count++</c> on a volatile field is a read and a write, each a scheduling point, so an update
/// can be lost between them.
/// </summary>
public sealed class VolatileCounter : IConcurrentProgram
{
    private volatile int _count;

    public void Run()
    {
        var a = new Thread(Increment);
        var b = new Thread(Increment);
        a.Start();
        b.Start();
        a.Join();
        b.Join();
        Check.That(_count == 2, $"count is {_count}, expected 2");
    }

    private void Increment() => _count++;
}
