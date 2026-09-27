namespace RaceFinder.Programs.Buggy;

/// <summary>
/// The main thread sleeps 100 ms "to let the worker start", then reads the worker's result. Nothing
/// says the worker has run by then: on a busy machine it may not even have started.
/// </summary>
public sealed class SleepToStart : IConcurrentProgram
{
    private volatile int _result;

    public void Run()
    {
        var worker = new Thread(() => _result = 42);
        worker.Start();
        Thread.Sleep(100);
        var result = _result;
        worker.Join();
        Check.That(result == 42, $"result is {result} after sleeping 100 ms, expected 42");
    }
}
