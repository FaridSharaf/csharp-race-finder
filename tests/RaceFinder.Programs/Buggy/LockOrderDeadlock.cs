namespace RaceFinder.Programs.Buggy;

/// <summary>One thread locks A then B, the other B then A. If each gets its first lock, neither gets the second.</summary>
public sealed class LockOrderDeadlock : IConcurrentProgram
{
    private readonly object _a = new();
    private readonly object _b = new();
    private int _transfers;

    public void Run()
    {
        var first = new Thread(() => Transfer(_a, _b));
        var second = new Thread(() => Transfer(_b, _a));
        first.Start();
        second.Start();
        first.Join();
        second.Join();
        Check.That(_transfers == 2, $"transfers is {_transfers}, expected 2");
    }

    private void Transfer(object from, object to)
    {
        lock (from)
        {
            lock (to)
            {
                _transfers++;
            }
        }
    }
}
