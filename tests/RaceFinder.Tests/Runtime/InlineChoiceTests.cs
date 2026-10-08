using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

/// <summary>How each strategy decides whether a continuation runs inline.</summary>
public class InlineChoiceTests
{
    private readonly ManagedThread[] _threads;

    public InlineChoiceTests()
    {
        var model = new SchedulerModel();
        _threads = [model.AddThread(), model.AddThread(), model.AddThread()];
    }

    [Fact]
    public void Random_inlining_is_the_same_for_a_seed_and_gives_both_answers()
    {
        var a = new RandomStrategy(7);
        var b = new RandomStrategy(7);

        var picks = Enumerable.Range(0, 50).Select(_ => a.PickInline(_threads[0])).ToList();

        Assert.Equal(picks, Enumerable.Range(0, 50).Select(_ => b.PickInline(_threads[0])));
        Assert.Contains(true, picks);
        Assert.Contains(false, picks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Replay_takes_the_logged_inline_choice(bool inline)
    {
        var replay = new ReplayStrategy([new LogEvent(1, EventKind.Cont, "task @3", "A.Load:9", new Choice(Inline: inline))]);

        Assert.Equal(inline, replay.PickInline(_threads[1]));
    }

    [Fact]
    public void Replay_diverges_when_the_log_has_no_inline_choice_here()
    {
        var replay = new ReplayStrategy([new LogEvent(1, EventKind.Begin, "", "", Choice.Picked(2))]);

        var e = Assert.Throws<ReplayDivergedException>(() => replay.PickInline(_threads[1]));

        Assert.Contains("CONT", e.Message);
        Assert.Throws<ReplayDivergedException>(() => new ReplayStrategy([]).PickInline(_threads[1]));
    }

    [Fact]
    public void Pct_inlining_gives_both_answers_and_leaves_thread_picks_alone()
    {
        var plain = new PctStrategy(11, depth: 3, k: 20);
        var withInline = new PctStrategy(11, depth: 3, k: 20);
        var answers = new List<bool>();

        for (var step = 0; step < 40; step++)
        {
            var enabled = _threads.Skip(step % 2).ToList();
            answers.Add(withInline.PickInline(_threads[0]));
            Assert.Equal(plain.PickThread(enabled), withInline.PickThread(enabled));
        }

        Assert.Contains(true, answers);
        Assert.Contains(false, answers);
    }
}
