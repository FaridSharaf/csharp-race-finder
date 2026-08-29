namespace RaceFinder.Programs.Buggy;

/// <summary>
/// Two threads run <c>_count++</c> on a volatile int. The increment is a read and a write, so both
/// threads can read 0 and both write 1.
/// </summary>
public sealed class LostUpdate : IConcurrentProgram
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
