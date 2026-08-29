namespace RaceFinder.Programs.Correct;

/// <summary>Two threads increment with <c>Interlocked.Increment</c>, which can't lose an update.</summary>
public sealed class InterlockedCounter : IConcurrentProgram
{
    private int _count;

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

    private void Increment() => Interlocked.Increment(ref _count);
}
