using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RaceFinder.Runtime;

public static partial class Hooks
{
    /// <summary>
    /// What the clocks read when a run begins: 2026-01-01T00:00:00Z. Local time in a run is the same,
    /// with an offset of 0, so a run gives the same values on every machine.
    /// </summary>
    public static readonly DateTime VirtualEpoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly ConditionalWeakTable<Stopwatch, VirtualStopwatch> Stopwatches = [];

    /// <summary>Replaces <c>Thread.Sleep(ms)</c>. In a run it takes no real time: the clock moves to its deadline.</summary>
    public static void ThreadSleep(int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        Sleep(millisecondsTimeout, site);
    }

    public static void ThreadSleep(TimeSpan timeout, string site) => Sleep(Milliseconds(timeout, nameof(timeout)), site);

    /// <summary>Replaces <c>Thread.Yield()</c>: in a run, a plain scheduling point.</summary>
    public static bool ThreadYield(string site)
    {
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return Thread.Yield();
        }

        run.Schedule(me, _ => Operation.Sleep(0, site));
        return true;
    }

    // ---- Clocks. Reading one isn't a scheduling point and isn't logged; the value depends only on the schedule. ----

    public static DateTime ClockUtcNow(string site) => VirtualNow() is { } ms ? VirtualEpoch.AddMilliseconds(ms) : DateTime.UtcNow;

    public static DateTime ClockNow(string site) =>
        VirtualNow() is { } ms ? DateTime.SpecifyKind(VirtualEpoch.AddMilliseconds(ms), DateTimeKind.Local) : DateTime.Now;

    public static DateTimeOffset ClockOffsetUtcNow(string site) =>
        VirtualNow() is { } ms ? new DateTimeOffset(VirtualEpoch.AddMilliseconds(ms)) : DateTimeOffset.UtcNow;

    public static DateTimeOffset ClockOffsetNow(string site) =>
        VirtualNow() is { } ms ? new DateTimeOffset(VirtualEpoch.AddMilliseconds(ms).Ticks, TimeSpan.Zero) : DateTimeOffset.Now;

    /// <summary>Milliseconds since the run began, in place of milliseconds since the machine started.</summary>
    public static int ClockTickCount(string site) => VirtualNow() is { } ms ? unchecked((int)ms) : Environment.TickCount;

    public static long ClockTickCount64(string site) => VirtualNow() ?? Environment.TickCount64;

    /// <summary>Replaces <c>Stopwatch.GetTimestamp()</c>, in <see cref="Stopwatch.Frequency"/> units like the real one.</summary>
    public static long ClockTimestamp(string site) => VirtualNow() is { } ms ? ToTimestamp(ms) : Stopwatch.GetTimestamp();

    /// <summary>Replaces <c>Stopwatch.GetElapsedTime(start)</c>, which reads the timestamp itself.</summary>
    public static TimeSpan ClockElapsedTime(long startingTimestamp, string site) =>
        Stopwatch.GetElapsedTime(startingTimestamp, ClockTimestamp(site));

    // ---- Stopwatch instances keep their own virtual start and elapsed time while a run uses them. ----

    public static Stopwatch StopwatchStartNew(string site)
    {
        var stopwatch = new Stopwatch();
        StopwatchStart(stopwatch, site);
        return stopwatch;
    }

    public static void StopwatchStart(Stopwatch stopwatch, string site) => Watch(stopwatch, w => w.Start(), s => s.Start());

    public static void StopwatchStop(Stopwatch stopwatch, string site) => Watch(stopwatch, w => w.Stop(), s => s.Stop());

    public static void StopwatchReset(Stopwatch stopwatch, string site) => Watch(stopwatch, w => w.Reset(), s => s.Reset());

    public static void StopwatchRestart(Stopwatch stopwatch, string site) => Watch(stopwatch, w => w.Restart(), s => s.Restart());

    public static TimeSpan StopwatchElapsed(Stopwatch stopwatch, string site) =>
        VirtualWatch(stopwatch) is { } w ? TimeSpan.FromMilliseconds(w.ElapsedMilliseconds) : stopwatch.Elapsed;

    public static long StopwatchElapsedMilliseconds(Stopwatch stopwatch, string site) =>
        VirtualWatch(stopwatch)?.ElapsedMilliseconds ?? stopwatch.ElapsedMilliseconds;

    public static long StopwatchElapsedTicks(Stopwatch stopwatch, string site) =>
        VirtualWatch(stopwatch) is { } w ? ToTimestamp(w.ElapsedMilliseconds) : stopwatch.ElapsedTicks;

    public static bool StopwatchIsRunning(Stopwatch stopwatch, string site) => VirtualWatch(stopwatch)?.IsRunning ?? stopwatch.IsRunning;

    private static void Sleep(int milliseconds, string site)
    {
        if (Scheduler.Current is not { Run: { } run } me)
        {
            Thread.Sleep(milliseconds);
            return;
        }

        run.Schedule(me, _ => Operation.Sleep(milliseconds, site));
    }

    /// <summary>The run's virtual time, or null outside a run (and inside a static constructor).</summary>
    private static long? VirtualNow() => Scheduler.Current is { Run: { } run } ? run.Now : null;

    private static long ToTimestamp(long milliseconds) => milliseconds * Stopwatch.Frequency / 1000;

    private static void Watch(Stopwatch stopwatch, Action<VirtualStopwatch> inRun, Action<Stopwatch> outside)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        if (Scheduler.Current is { Run: { } run })
        {
            var watch = VirtualWatch(stopwatch);
            if (watch is null)
            {
                watch = new VirtualStopwatch(run);
                Stopwatches.AddOrUpdate(stopwatch, watch);
            }

            inRun(watch);
            return;
        }

        outside(stopwatch);
    }

    /// <summary>The virtual state of a stopwatch this run has used; null outside a run, or if the run hasn't used it.</summary>
    private static VirtualStopwatch? VirtualWatch(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        return Scheduler.Current is { Run: { } run } && Stopwatches.TryGetValue(stopwatch, out var watch) && watch.Run == run ? watch : null;
    }

    /// <summary>
    /// A stopwatch on the virtual clock. A stopwatch first used in a run starts there stopped at 0, even if
    /// it ran before the run.
    /// </summary>
    private sealed class VirtualStopwatch(Scheduler run)
    {
        private long? _startedAt;
        private long _elapsed;

        public Scheduler Run { get; } = run;

        public bool IsRunning => _startedAt is not null;

        public long ElapsedMilliseconds => _elapsed + (_startedAt is { } started ? Run.Now - started : 0);

        public void Start() => _startedAt ??= Run.Now;

        public void Stop()
        {
            _elapsed = ElapsedMilliseconds;
            _startedAt = null;
        }

        public void Reset()
        {
            _elapsed = 0;
            _startedAt = null;
        }

        public void Restart()
        {
            _elapsed = 0;
            _startedAt = Run.Now;
        }
    }
}
