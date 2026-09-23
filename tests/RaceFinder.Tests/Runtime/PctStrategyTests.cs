using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

public class PctStrategyTests
{
    private readonly SchedulerModel _model = new();

    private List<ManagedThread> Threads(int count) => Enumerable.Range(0, count).Select(_ => _model.AddThread()).ToList();

    [Fact]
    public void The_same_seed_gives_the_same_change_points_and_picks()
    {
        var threads = Threads(4);
        List<int> Picks(PctStrategy pct) => Enumerable.Range(0, 60).Select(i => pct.PickThread(threads.Skip(i % 3).ToList()).Id).ToList();

        var a = new PctStrategy(9, depth: 4, k: 50);
        var b = new PctStrategy(9, depth: 4, k: 50);

        Assert.Equal(a.ChangePoints, b.ChangePoints);
        Assert.Equal(Picks(a), Picks(b));
    }

    [Theory]
    [InlineData(1, 10, 0)]
    [InlineData(3, 10, 2)]
    [InlineData(5, 2, 2)]
    public void It_draws_depth_minus_one_distinct_change_points(int depth, int k, int expected)
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var points = new PctStrategy(seed, depth, k).ChangePoints;

            Assert.Equal(expected, points.Count);
            Assert.Equal(points.Count, points.Distinct().Count());
            Assert.All(points, p => Assert.InRange(p, 1, k));
        }
    }

    [Fact]
    public void Without_change_points_the_highest_priority_thread_always_runs()
    {
        var threads = Threads(3);
        var pct = new PctStrategy(5, depth: 1, k: 100);

        var picks = Enumerable.Range(0, 100).Select(_ => pct.PickThread(threads)).Distinct().ToList();

        var only = Assert.Single(picks);
        Assert.Equal(threads.Max(pct.PriorityOf), pct.PriorityOf(only));
    }

    [Fact]
    public void A_thread_picked_at_a_change_point_drops_below_the_rest()
    {
        var threads = Threads(3);
        var pct = new PctStrategy(1, depth: 2, k: 1);

        var first = pct.PickThread(threads);
        var second = pct.PickThread(threads);

        Assert.NotEqual(first, second);
        Assert.Equal(1, pct.PriorityOf(first));
        Assert.All(threads.Where(t => t != first), t => Assert.True(pct.PriorityOf(t) > pct.PriorityOf(first)));
    }

    [Fact]
    public void A_later_drop_ranks_lower()
    {
        var threads = Threads(2);
        var pct = new PctStrategy(3, depth: 3, k: 2);

        var first = pct.PickThread(threads);
        var second = pct.PickThread(threads);

        Assert.NotEqual(first, second);
        Assert.Equal(first, pct.PickThread(threads));
        Assert.Equal(2, pct.PriorityOf(first));
        Assert.Equal(1, pct.PriorityOf(second));
    }

    [Fact]
    public void A_new_thread_ranks_above_every_dropped_one()
    {
        var threads = Threads(2);
        var pct = new PctStrategy(4, depth: 2, k: 1);

        var dropped = pct.PickThread([threads[0]]);

        Assert.Equal(threads[1], pct.PickThread(threads));
        Assert.True(pct.PriorityOf(threads[1]) > pct.PriorityOf(dropped));
    }

    [Fact]
    public void After_ten_times_k_steps_picks_are_random()
    {
        var threads = Threads(2);
        var pct = new PctStrategy(8, depth: 1, k: 5);

        var early = Enumerable.Range(0, pct.FairAfter).Select(_ => pct.PickThread(threads)).Distinct().Count();
        var late = Enumerable.Range(0, 100).Select(_ => pct.PickThread(threads)).Distinct().Count();

        Assert.Equal(1, early);
        Assert.Equal(2, late);
    }

    [Fact]
    public void A_pulse_wakes_the_waiter_with_the_highest_priority()
    {
        var threads = Threads(3);
        var pct = new PctStrategy(6, depth: 1, k: 10);
        var top = pct.PickThread(threads);

        Assert.Equal(top, pct.PickWaiter([.. threads.Where(t => t != top), top]));
    }

    [Fact]
    public void It_says_which_search_it_is()
    {
        Assert.Equal(RaceFinder.Log.RunSearch.Pct(3, 57), new PctStrategy(1, 3, 57).Search);
    }
}
