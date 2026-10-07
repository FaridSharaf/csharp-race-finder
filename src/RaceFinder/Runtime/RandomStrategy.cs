namespace RaceFinder.Runtime;

/// <summary>
/// Picks uniformly at random with a seeded <see cref="Random"/>, so the same seed gives the same
/// picks. When there is only one choice it does not draw, so a run's random sequence is used only
/// for real decisions. Whether a continuation runs inline is a fair coin.
/// </summary>
public sealed class RandomStrategy(int seed) : IStrategy
{
    private readonly Random _random = new(seed);

    public int Seed { get; } = seed;

    public ManagedThread PickThread(IReadOnlyList<ManagedThread> enabled) => Pick(enabled);

    public ManagedThread PickWaiter(IReadOnlyList<ManagedThread> waiters) => Pick(waiters);

    public bool PickInline(ManagedThread current) => _random.Next(2) == 0;

    private ManagedThread Pick(IReadOnlyList<ManagedThread> list) => list.Count switch
    {
        0 => throw new ArgumentException("there is nothing to pick from", nameof(list)),
        1 => list[0],
        _ => list[_random.Next(list.Count)],
    };
}
