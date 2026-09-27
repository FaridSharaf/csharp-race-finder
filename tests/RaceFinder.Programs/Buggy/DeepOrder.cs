namespace RaceFinder.Programs.Buggy;

/// <summary>
/// Three threads of 30 steps each. T1 moves a phase to 1 at its step 5 and to 2 at its step 25, and notes
/// whether T3 has finished by then. T2 looks at its step 15. The check fails only if T2 sees phase 1
/// (it ran between T1's two writes) and T3 had already run all its steps before T1's first write: a bug
/// of depth 3 that a random walk almost never lines up.
/// </summary>
public sealed class DeepOrder : IConcurrentProgram
{
    private const int Steps = 30;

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
            switch (i)
            {
                case 5:
                    _thirdDoneAtPhase1 = _thirdDone;
                    _phase = 1;
                    break;
                case 25:
                    _phase = 2;
                    break;
                default:
                    _noise = i;
                    break;
            }
        }
    }

    private void Second()
    {
        for (var i = 0; i < Steps; i++)
        {
            if (i == 15)
            {
                if (_phase == 1 && _thirdDoneAtPhase1)
                {
                    _hit = true;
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
