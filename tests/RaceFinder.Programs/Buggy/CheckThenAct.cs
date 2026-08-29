namespace RaceFinder.Programs.Buggy;

/// <summary>
/// Booking asks <c>Available()</c> and then calls <c>Book()</c>, each under the lock but as two
/// separate steps. Both threads can see the last seat free and both take it.
/// </summary>
public sealed class CheckThenAct : IConcurrentProgram
{
    private readonly object _lock = new();
    private int _seats = 1;

    public void Run()
    {
        var a = new Thread(TryBook);
        var b = new Thread(TryBook);
        a.Start();
        b.Start();
        a.Join();
        b.Join();
        Check.That(_seats >= 0, $"seats is {_seats}, overbooked");
    }

    private void TryBook()
    {
        if (Available())
        {
            Book();
        }
    }

    private bool Available()
    {
        lock (_lock)
        {
            return _seats > 0;
        }
    }

    private void Book()
    {
        lock (_lock)
        {
            _seats--;
        }
    }
}
