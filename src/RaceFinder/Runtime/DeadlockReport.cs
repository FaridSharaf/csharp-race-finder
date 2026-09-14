using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>One thread that can't go ahead when a run deadlocks.</summary>
/// <param name="Thread">The thread id.</param>
/// <param name="Wants">What it waits for, as the report says it: <c>wants @1</c>, <c>joins T2</c>, <c>waits on @3</c>.</param>
/// <param name="Site">Where it waits.</param>
/// <param name="WaitsFor">The threads holding what it waits for, in id order; empty when nobody holds it (an event, a missing pulse).</param>
/// <param name="Description">The thread's line in the report when it isn't part of the cycle.</param>
public sealed record BlockedThread(int Thread, string Wants, string Site, IReadOnlyList<int> WaitsFor, string Description);

/// <summary>A link of a lock cycle: the thread, what it holds that the previous thread wants, and what it wants.</summary>
/// <param name="Thread">The thread id.</param>
/// <param name="Holds">The object the previous thread in the cycle waits for, or null when that thread joins this one.</param>
/// <param name="HeldSince">Where this thread took <paramref name="Holds"/>.</param>
/// <param name="Wants">What it waits for, as in <see cref="BlockedThread.Wants"/>.</param>
/// <param name="Site">Where it waits.</param>
public sealed record CycleLink(int Thread, string? Holds, string? HeldSince, string Wants, string Site)
{
    public override string ToString()
    {
        var holds = Holds is null ? "" : $"holds {Holds}{(HeldSince is { } since ? $" (since {since})" : "")} and ";
        return $"{LogText.ThreadName(Thread)} {holds}{Wants} at {Site}";
    }
}

/// <summary>
/// Why a run deadlocked: the shortest cycle of threads each waiting for the next, if there is one, and
/// every other thread that can't go ahead. <see cref="ToString"/> is the outcome's message.
/// </summary>
public sealed record DeadlockReport(IReadOnlyList<CycleLink> Cycle, IReadOnlyList<BlockedThread> Blocked)
{
    public bool HasCycle => Cycle.Count > 0;

    /// <summary>Blocked threads that aren't in the cycle, in id order.</summary>
    public IEnumerable<BlockedThread> Others => Blocked.Where(b => Cycle.All(c => c.Thread != b.Thread));

    public override string ToString()
    {
        var lines = new List<string>();
        if (HasCycle)
        {
            var names = Cycle.Select(c => LogText.ThreadName(c.Thread)).Append(LogText.ThreadName(Cycle[0].Thread));
            lines.Add("lock cycle: " + string.Join(" -> ", names));
            lines.AddRange(Cycle.Select(c => "  " + c));
            var others = Others.ToList();
            if (others.Count > 0)
            {
                lines.Add("also blocked:");
                lines.AddRange(others.Select(b => "  " + b.Description));
            }
        }
        else
        {
            lines.Add("no lock cycle");
            lines.AddRange(Blocked.Select(b => "  " + b.Description));
        }

        return string.Join("\n", lines);
    }
}
