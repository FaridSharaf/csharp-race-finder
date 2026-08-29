using System.Runtime.CompilerServices;

namespace RaceFinder.Programs.Correct;

/// <summary>
/// The fixed <c>CheckThenAct</c>: the check and the booking happen under one lock. The booking calls
/// a helper that takes the same lock again, and <c>Available()</c> is a synchronized method on the
/// same object, so it also covers reentrancy and <c>[MethodImpl(Synchronized)]</c>.
/// </summary>
public sealed class AtomicBooking : IConcurrentProgram
{
    private int _seats = 1;
    private int _booked;

    public void Run()
    {
        var a = new Thread(TryBook);
        var b = new Thread(TryBook);
        a.Start();
        b.Start();
        a.Join();
        b.Join();
        Check.That(_seats == 0, $"seats is {_seats}, expected 0");
        Check.That(_booked == 1, $"booked is {_booked}, expected 1");
    }

    private void TryBook()
    {
        lock (this)
        {
            if (Available())
            {
                Take();
            }
        }
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    private bool Available() => _seats > 0;

    private void Take()
    {
        lock (this)
        {
            _seats--;
            _booked++;
        }
    }
}
