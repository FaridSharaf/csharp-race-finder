namespace RaceFinder.Programs.Smoke;

/// <summary>
/// Starts two threads that each set a flag, joins both, and checks both flags.
/// Correct under every order; used to check that the build and rewrite steps work.
/// </summary>
public sealed class TwoThreadsJoin : IConcurrentProgram
{
    private volatile bool _first;
    private volatile bool _second;

    public void Run()
    {
        var t1 = new Thread(() => _first = true);
        var t2 = new Thread(() => _second = true);
        t1.Start();
        t2.Start();
        t1.Join();
        t2.Join();
        Check.That(_first && _second, "both threads should have run");
    }
}
