namespace RaceFinder.Programs.Correct;

/// <summary>
/// The fixed <c>DeepOrder</c>: T1 moves the phase from 0 to 2 inside one lock, and T2 looks under the
/// same lock, so it can never see phase 1.
/// </summary>
public sealed class DeepOrderLocked : IConcurrentProgram
{
    private const int Steps = 30;

    private readonly object _lock = new();
    private volatile int _phase;
    private volatile bool _thirdDone;
    private volatile bool _thirdDoneAtPhase1;
    private volatile int _noise;
    private volatile bool _hit;

    public void Run()
    {
        var first = new Thread(First);
        var second = new Thread(Second);
        var third = new Thread(Third);
        first.Start();
        second.Start();
        third.Start();
        first.Join();
        second.Join();
        third.Join();
        Check.That(!_hit, "T2 saw phase 1 after T3 had finished");
    }

    private void First()
    {
        for (var i = 0; i < Steps; i++)
        {
            if (i == 5)
            {
                lock (_lock)
                {
                    _thirdDoneAtPhase1 = _thirdDone;
                    _phase = 1;
                    _noise = i;
                    _phase = 2;
                }
            }
            else
            {
                _noise = i;
            }
        }
    }

    private void Second()
    {
        for (var i = 0; i < Steps; i++)
        {
            if (i == 15)
            {
                lock (_lock)
                {
                    if (_phase == 1 && _thirdDoneAtPhase1)
                    {
                        _hit = true;
                    }
                }
            }
            else
            {
                _noise = i;
            }
        }
    }

    private void Third()
    {
        for (var i = 0; i < Steps - 1; i++)
        {
            _noise = i;
        }

        _thirdDone = true;
    }
}
