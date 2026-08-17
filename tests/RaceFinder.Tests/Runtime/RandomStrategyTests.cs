using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

public class RandomStrategyTests
{
    private static IReadOnlyList<ManagedThread> Threads(int count)
    {
        var model = new SchedulerModel();
        return Enumerable.Range(0, count).Select(_ => model.AddThread()).ToList();
    }

    private static List<int> Picks(int seed, IReadOnlyList<ManagedThread> threads, int count)
    {
        var strategy = new RandomStrategy(seed);
        return Enumerable.Range(0, count).Select(_ => strategy.PickThread(threads).Id).ToList();
    }

    [Fact]
    public void The_same_seed_gives_the_same_picks()
    {
        var threads = Threads(5);

        Assert.Equal(Picks(42, threads, 200), Picks(42, threads, 200));
    }

    [Fact]
    public void Different_seeds_give_different_picks()
    {
        var threads = Threads(5);

        Assert.NotEqual(Picks(1, threads, 200), Picks(2, threads, 200));
    }

    [Fact]
    public void Every_pick_comes_from_the_list_and_every_entry_gets_picked()
    {
        var threads = Threads(4).Skip(1).ToList();

        var picks = Picks(7, threads, 500);

        Assert.All(picks, id => Assert.InRange(id, 1, 3));
        Assert.Equal([1, 2, 3], picks.Distinct().Order());
    }

    [Fact]
    public void A_single_choice_does_not_use_up_a_random_number()
    {
        var one = Threads(1);
        var three = Threads(3);
        var plain = new RandomStrategy(9);
        var mixed = new RandomStrategy(9);

        var expected = Enumerable.Range(0, 50).Select(_ => plain.PickThread(three).Id).ToList();
        var actual = Enumerable.Range(0, 50).Select(_ =>
        {
            mixed.PickThread(one);
            mixed.PickWaiter(one);
            return mixed.PickThread(three).Id;
        }).ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Waiters_are_picked_from_the_same_sequence()
    {
        var threads = Threads(3);
        var a = new RandomStrategy(5);
        var b = new RandomStrategy(5);

        Assert.Equal(a.PickThread(threads), b.PickWaiter(threads));
    }

    [Fact]
    public void An_empty_list_is_an_error()
    {
        Assert.Throws<ArgumentException>(() => new RandomStrategy(1).PickThread([]));
    }
}
