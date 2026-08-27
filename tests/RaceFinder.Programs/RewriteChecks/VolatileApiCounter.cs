namespace RaceFinder.Programs.RewriteChecks;

/// <summary>A read and a write through the Volatile class: an update can be lost between them.</summary>
public sealed class VolatileApiCounter : IConcurrentProgram
{
    private int _count;

    public void Run()
    {
        var a = Threads.Start(Increment);
        var b = Threads.Start(Increment);
        Threads.Join(a, b);
        Check.That(_count == 2, $"count is {_count}, expected 2");
    }

    private void Increment()
    {
        var value = Volatile.Read(ref _count);
        Volatile.Write(ref _count, value + 1);
    }
}
