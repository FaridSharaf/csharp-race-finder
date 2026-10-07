using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>
/// Probabilistic concurrency testing (Burckhardt et al., ASPLOS 2010). Each thread gets a random priority
/// the first time it shows up in an enabled list, and every pick is the enabled thread with the highest
/// priority. At <c>depth - 1</c> random change points the thread just picked drops below every starting
/// priority. A bug that needs <c>depth</c> orderings to line up is then found with probability at least
/// <c>1 / (n · k^(depth-1))</c> per run, for <c>n</c> threads and <c>k</c> steps.
/// </summary>
public sealed class PctStrategy : IStrategy
{
    private readonly Random _random;

    // Inline decisions draw from their own sequence, so they don't change which threads are picked.
    private readonly Random _inline;

    // Thread ids from the highest starting priority to the lowest.
    private readonly List<int> _order = [];

    // Threads that a change point dropped, with the number of that change point.
    private readonly Dictionary<int, int> _dropped = [];

    private readonly HashSet<int> _changePoints = [];
    private int _step;

    /// <param name="seed">The run seed.</param>
    /// <param name="depth">The bug depth: <c>depth - 1</c> change points are drawn.</param>
    /// <param name="k">The estimated number of steps (calls to <see cref="PickThread"/>) in a run.</param>
    public PctStrategy(int seed, int depth, int k)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        Seed = seed;
        Depth = depth;
        K = k;
        _random = new Random(seed);
        _inline = new Random(unchecked(seed ^ 0x5bd1e995));

        // Distinct steps from 1 to k; with fewer than depth - 1 steps, every one of them.
        var count = Math.Min(depth - 1, k);
        while (_changePoints.Count < count)
        {
            _changePoints.Add(_random.Next(1, k + 1));
        }
    }

    public int Seed { get; }

    public int Depth { get; }

    public int K { get; }

    public RunSearch Search => RunSearch.Pct(Depth, K);

    /// <summary>The change points, in step order.</summary>
    public IReadOnlyList<int> ChangePoints => _changePoints.Order().ToList();

    /// <summary>
    /// After this many steps, the rest of the run picks at random, so a high-priority thread that spins
    /// waiting for a low-priority one can't starve it until the step limit.
    /// </summary>
    public int FairAfter => 10 * K;

    public ManagedThread PickThread(IReadOnlyList<ManagedThread> enabled)
    {
        if (enabled.Count == 0)
        {
            throw new ArgumentException("there is nothing to pick from", nameof(enabled));
        }

        _step++;
        Meet(enabled);
        if (_step > FairAfter)
        {
            return enabled.Count == 1 ? enabled[0] : enabled[_random.Next(enabled.Count)];
        }

        var picked = Highest(enabled);
        if (_changePoints.Contains(_step))
        {
            _dropped[picked.Id] = ChangePoints.ToList().IndexOf(_step) + 1;
        }

        return picked;
    }

    public ManagedThread PickWaiter(IReadOnlyList<ManagedThread> waiters)
    {
        Meet(waiters);
        return Highest(waiters);
    }

    /// <summary>
    /// A fair coin. PCT's guarantee is about thread priorities; inlining is a separate yes-or-no for each
    /// continuation, so both answers stay possible at every depth.
    /// </summary>
    public bool PickInline(ManagedThread current) => _inline.Next(2) == 0;

    /// <summary>Gives threads seen for the first time a random place among the starting priorities.</summary>
    private void Meet(IReadOnlyList<ManagedThread> threads)
    {
        foreach (var thread in threads)
        {
            if (!_order.Contains(thread.Id))
            {
                _order.Insert(_random.Next(_order.Count + 1), thread.Id);
            }
        }
    }

    /// <summary>
    /// The thread with the highest priority. A thread dropped at change point <c>j</c> has priority
    /// <c>depth - j</c>, below every starting priority, so a later drop ranks lower.
    /// </summary>
    private ManagedThread Highest(IReadOnlyList<ManagedThread> threads) =>
        threads.MaxBy(t => _dropped.TryGetValue(t.Id, out var j) ? Depth - j : Depth + _order.Count - _order.IndexOf(t.Id))!;

    /// <summary>A thread's priority now: higher goes first. For tests and reports.</summary>
    public int PriorityOf(ManagedThread thread) =>
        _dropped.TryGetValue(thread.Id, out var j) ? Depth - j
        : _order.IndexOf(thread.Id) is var i and >= 0 ? Depth + _order.Count - i
        : throw new ArgumentException($"{thread} has no priority yet", nameof(thread));
}
