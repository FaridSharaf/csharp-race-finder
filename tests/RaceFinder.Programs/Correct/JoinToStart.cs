namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>SleepToStart</c>: the main thread joins the worker instead of sleeping.</summary>
public sealed class JoinToStart : IConcurrentProgram
{
    private volatile int _result;

    public void Run()
    {
        var worker = new Thread(() => _result = 42);
        worker.Start();
        worker.Join();
        Check.That(_result == 42, $"result is {_result}, expected 42");
    }
}
