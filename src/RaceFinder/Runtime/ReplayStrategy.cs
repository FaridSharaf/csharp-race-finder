using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>
/// Makes the same decisions as a logged run, and checks every event of the new run against the log,
/// decisions or not. The first difference throws <see cref="ReplayDivergedException"/>: a program that
/// depends on something other than thread order (hash codes, the clock, unseeded randomness) would
/// otherwise quietly replay a different run.
/// </summary>
public sealed class ReplayStrategy(IReadOnlyList<LogEvent> events) : IStrategy
{
    private int _next;

    public ReplayStrategy(RunLog log)
        : this(log.Events)
    {
    }

    /// <summary>How many logged events the run has matched so far.</summary>
    public int Matched => _next;

    public ManagedThread PickThread(IReadOnlyList<ManagedThread> enabled)
    {
        var expected = Expected("the scheduler had to pick a thread");
        if (!expected.IsDecision)
        {
            throw Diverged($"the scheduler had to pick from {Names(enabled)}, but the log has no decision here");
        }

        return enabled.FirstOrDefault(t => t.Id == expected.Thread)
            ?? throw Diverged($"the log picks {LogText.ThreadName(expected.Thread)}, but only {Names(enabled)} can go ahead");
    }

    public ManagedThread PickWaiter(IReadOnlyList<ManagedThread> waiters)
    {
        var expected = Expected("a pulse had to pick a waiter");
        if (expected.Kind != EventKind.Pulse || expected.Choice.Wakes is not int wakes)
        {
            throw Diverged($"a pulse had to pick one of {Names(waiters)}, but the log has no pulse choice here");
        }

        return waiters.FirstOrDefault(t => t.Id == wakes)
            ?? throw Diverged($"the log wakes {LogText.ThreadName(wakes)}, but only {Names(waiters)} are waiting");
    }

    public bool PickInline(ManagedThread current)
    {
        var expected = Expected("a continuation had to run inline or be queued");
        if (expected.Kind != EventKind.Cont || expected.Choice.Inline is not bool inline)
        {
            throw Diverged($"{current} had to decide whether a continuation runs inline, but the log has no CONT choice here");
        }

        return inline;
    }

    public void Recorded(LogEvent e)
    {
        if (_next >= events.Count)
        {
            throw new ReplayDivergedException(_next + 1, null, LogWriter.FormatEvent(_next + 1, e), "the run went past the end of the log");
        }

        if (events[_next] != e)
        {
            throw new ReplayDivergedException(_next + 1, LogWriter.FormatEvent(_next + 1, events[_next]), LogWriter.FormatEvent(_next + 1, e));
        }

        _next++;
    }

    /// <summary>Called when the run has ended: every logged event must have been matched.</summary>
    public void Finish()
    {
        if (_next < events.Count)
        {
            throw new ReplayDivergedException(_next + 1, LogWriter.FormatEvent(_next + 1, events[_next]), null, "the run ended before the log did");
        }
    }

    private LogEvent Expected(string what) =>
        _next < events.Count
            ? events[_next]
            : throw new ReplayDivergedException(_next + 1, null, null, $"{what}, but the log has ended");

    private ReplayDivergedException Diverged(string detail) =>
        new(_next + 1, LogWriter.FormatEvent(_next + 1, events[_next]), null, detail);

    private static string Names(IEnumerable<ManagedThread> threads) => string.Join(", ", threads.Select(t => t.Name));
}
