namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>SemaphoreLeak</c>: the permit goes back in a <c>finally</c>, bad job or not.</summary>
public sealed class SemaphoreFinally : IConcurrentProgram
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
            try
            {
                if (_next == _jobs.Length)
                {
                    return;
                }

                var job = _jobs[_next++];
                if (job < 0)
                {
                    continue;
                }

                _total += job;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
