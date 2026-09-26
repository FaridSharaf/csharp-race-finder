namespace RaceFinder.Programs.Buggy;

/// <summary>
/// Two workers take jobs from a shared list while holding a <see cref="SemaphoreSlim"/> permit. A bad
/// job makes a worker return early and skip <c>Release</c>, so the other worker waits forever, unless it
/// had already finished the list.
/// </summary>
public sealed class SemaphoreLeak : IConcurrentProgram
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int[] _jobs = [3, 5, -1, 4];
    private int _next;
    private int _total;

    public void Run()
    {
        var a = new Thread(Work);
        var b = new Thread(Work);
        a.Start();
        b.Start();
        a.Join();
        b.Join();
        Check.That(_total == 12, $"total is {_total}, expected 12");
    }

    private void Work()
    {
        while (true)
        {
            _gate.Wait();
            if (_next == _jobs.Length)
            {
                _gate.Release();
                return;
            }

            var job = _jobs[_next++];
            if (job < 0)
            {
                // Skip the bad job... and the Release with it.
                return;
            }

            _total += job;
            _gate.Release();
        }
    }
}
