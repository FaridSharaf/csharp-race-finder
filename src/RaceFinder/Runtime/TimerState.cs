namespace RaceFinder.Runtime;

/// <summary>
/// The scheduler's model of a <c>System.Threading.Timer</c>. Each timer has its own managed thread, which
/// sleeps until <see cref="Due"/>, runs the callback, and sleeps for the period if there is one.
/// </summary>
public sealed class TimerState : ResourceState
{
    internal TimerState(int id, int dueTime, int period)
        : base(id)
    {
        InitialDue = dueTime;
        InitialPeriod = period;
    }

    /// <summary>When the timer fires next, in virtual ms; null while it is stopped or between firings.</summary>
    public long? Due { get; private set; }

    /// <summary>The period in ms; 0 or less for a timer that fires once.</summary>
    public int Period { get; private set; }

    public bool Disposed { get; private set; }

    /// <summary>The timer's thread, once the timer is made.</summary>
    public ManagedThread? Thread { get; internal set; }

    /// <summary>True from a firing until the callback returns and the thread pauses again.</summary>
    internal bool Firing { get; private set; }

    private int InitialDue { get; }

    private int InitialPeriod { get; }

    /// <summary>A timer holds nothing anyone could wait for.</summary>
    public override string? HeldSince(ManagedThread thread) => null;

    internal void Start(long now) => Change(now, InitialDue, InitialPeriod);

    /// <summary>A due time of <see cref="Timeout.Infinite"/> stops the timer, whatever the period.</summary>
    internal void Change(long now, int dueTime, int period)
    {
        if (Disposed)
        {
            return;
        }

        Due = dueTime == Timeout.Infinite ? null : now + dueTime;
        Period = dueTime == Timeout.Infinite ? 0 : period;
    }

    internal void Dispose()
    {
        Disposed = true;
        Due = null;
    }

    internal void Fire()
    {
        Due = null;
        Firing = true;
    }

    /// <summary>
    /// The callback returned. Unless it changed the timer itself, a periodic timer is due again one period
    /// from now.
    /// </summary>
    internal void Fired(long now)
    {
        if (Firing && Due is null && Period > 0 && !Disposed)
        {
            Due = now + Period;
        }

        Firing = false;
    }

    /// <summary>The target of TCHANGE: <c>@n due 100ms</c>, <c>@n due 100ms every 50ms</c>, or <c>@n stopped</c>.</summary>
    internal string Describe(long now) => Due switch
    {
        null => $"{Name} stopped",
        { } due when Period > 0 => $"{Name} due {Log.LogText.Long(due - now)}ms every {Log.LogText.Int(Period)}ms",
        { } due => $"{Name} due {Log.LogText.Long(due - now)}ms",
    };
}
