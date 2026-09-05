namespace RaceFinder.Log;

/// <summary>Which search picked the threads of a run.</summary>
public enum SearchKind
{
    /// <summary>A seeded random walk.</summary>
    Random,

    /// <summary>Probabilistic concurrency testing with a bug depth and a step estimate.</summary>
    Pct,
}

/// <summary>
/// The search a run was made with, written in the log's <c>search</c> header as <c>random</c> or
/// <c>pct depth 3 k 57</c>. With the run seed it is enough to make the run again; replay doesn't need it.
/// </summary>
/// <param name="Kind">The search.</param>
/// <param name="Depth">PCT's bug depth; 0 for a random search.</param>
/// <param name="K">PCT's estimate of the steps in a run; 0 for a random search.</param>
public sealed record RunSearch(SearchKind Kind, int Depth = 0, int K = 0)
{
    public static readonly RunSearch Random = new(SearchKind.Random);

    public static RunSearch Pct(int depth, int k)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        return new RunSearch(SearchKind.Pct, depth, k);
    }
}
