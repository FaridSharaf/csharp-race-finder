namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Every way to make, start and join a thread that Milestone 1 handles.</summary>
public sealed class ThreadShapes : IConcurrentProgram
{
    private int _sum;

    public bool TimedJoinSawEnd { get; private set; }

    public void Run()
    {
        var withParameter = new Thread(o => Interlocked.Add(ref _sum, (int)o!));
        withParameter.Start(5);

        var withStack = new Thread(() => Interlocked.Add(ref _sum, 1), 256 * 1024);
        withStack.Start();

        var parameterAndStack = new Thread(o => Interlocked.Add(ref _sum, (int)o!), 256 * 1024);
        parameterAndStack.UnsafeStart(10);

        withParameter.Join();
        TimedJoinSawEnd = withStack.Join(0);
        withStack.Join();
        parameterAndStack.Join(TimeSpan.FromSeconds(1));
        parameterAndStack.Join();
        Check.That(_sum == 16, $"sum is {_sum}, expected 16");
    }
}
