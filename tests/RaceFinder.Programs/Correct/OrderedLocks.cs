namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>LockOrderDeadlock</c>: both threads lock A before B.</summary>
public sealed class OrderedLocks : IConcurrentProgram
{
    private readonly object _a = new();
    private readonly object _b = new();
    private int _transfers;

    public void Run()
    {
        var first = new Thread(Transfer);
        var second = new Thread(Transfer);
        first.Start();
        second.Start();
        first.Join();
        second.Join();
        Check.That(_transfers == 2, $"transfers is {_transfers}, expected 2");
    }

    private void Transfer()
    {
        lock (_a)
        {
            lock (_b)
            {
                _transfers++;
            }
        }
    }
}
