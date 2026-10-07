using RaceFinder.Log;

namespace RaceFinder.Runtime;

/// <summary>
/// The operation a paused thread is waiting to do. Each one is a scheduling point: the thread does
/// it only after the scheduler picks it.
/// </summary>
public sealed record Operation
{
    private Operation(EventKind kind, string site)
    {
        Kind = kind;
        Site = site;
    }

    public EventKind Kind { get; }

    public string Site { get; }

    /// <summary>
    /// The object the operation is on: the monitor for MENTER, MTRY and WAKE, the lock for LENTER and
    /// LTRY, and the semaphore, reader/writer lock or event for SWAIT, RENTER/UENTER/WENTER and EWAIT.
    /// </summary>
    public ResourceState? Resource { get; private init; }

    /// <summary>The monitor or <c>Lock</c> model, for MENTER, MTRY, WAKE, LENTER and LTRY.</summary>
    public MonitorState? Monitor => Resource as MonitorState;

    /// <summary>The mode for RENTER, UENTER and WENTER.</summary>
    public RwMode? Mode { get; private init; }

    /// <summary>The tasks, in the order given, for TWAITALL and TWAITANY. TWAIT has its task in <see cref="Resource"/>.</summary>
    public IReadOnlyList<TaskState>? Tasks { get; private init; }

    /// <summary>For SWAITASYNC: what the runtime completes once the call gets a permit.</summary>
    public object? Waiter { get; private init; }

    /// <summary>The thread to join, for JOIN.</summary>
    public ManagedThread? Thread { get; private init; }

    /// <summary>The field for VREAD, VWRITE and ATOMIC.</summary>
    public string? Field { get; private init; }

    /// <summary>The id of the object that owns <see cref="Field"/>, when it is known.</summary>
    public int? ObjectId { get; private init; }

    /// <summary>
    /// The timeout in milliseconds, or <see cref="System.Threading.Timeout.Infinite"/> (-1). When the
    /// thread pauses, a finite timeout becomes a deadline on the virtual clock; once that is the earliest
    /// deadline, the operation may go ahead without the thing it waits for and then returns false.
    /// A SLEEP only ever goes ahead that way.
    /// </summary>
    public int Timeout { get; private init; } = System.Threading.Timeout.Infinite;

    public bool Timed => Timeout >= 0;

    public static Operation Begin() => new(EventKind.Begin, "");

    public static Operation Start(string site) => new(EventKind.Start, site);

    /// <summary><c>new Timer(...)</c>: a START whose new thread is the timer's.</summary>
    public static Operation TimerStart(TimerState timer, string site) => new(EventKind.Start, site) { Resource = timer };

    /// <summary>
    /// A timer's thread waiting to fire: a SLEEP on the timer, with the timer's due time as its deadline.
    /// It goes ahead with no timeout once the timer is disposed, and the thread then ends.
    /// </summary>
    public static Operation TimerWait(TimerState timer, string site) => new(EventKind.Sleep, site) { Resource = timer, Timeout = System.Threading.Timeout.Infinite };

    public static Operation Join(ManagedThread thread, int timeout, string site) =>
        new(EventKind.Join, site) { Thread = thread, Timeout = Check(timeout) };

    public static Operation Enter(MonitorState monitor, string site) =>
        new(EventKind.MEnter, site) { Resource = monitor };

    /// <summary>
    /// <c>Monitor.TryEnter</c>. With no timeout (0) it is always enabled, and busy if another thread owns
    /// the monitor; with a timeout it waits for the monitor until its deadline is the earliest.
    /// </summary>
    public static Operation TryEnter(MonitorState monitor, string site, int timeout = 0) =>
        new(EventKind.MTry, site) { Resource = monitor, Timeout = Check(timeout) };

    /// <summary><c>Lock.Enter</c> or <c>Lock.EnterScope</c>.</summary>
    public static Operation LockEnter(MonitorState lockState, string site) =>
        new(EventKind.LEnter, site) { Resource = lockState };

    /// <summary><c>Lock.TryEnter</c>, with the same timeout rules as <see cref="TryEnter"/>.</summary>
    public static Operation LockTry(MonitorState lockState, string site, int timeout = 0) =>
        new(EventKind.LTry, site) { Resource = lockState, Timeout = Check(timeout) };

    public static Operation SemaphoreWait(SemaphoreState semaphore, int timeout, string site) =>
        new(EventKind.SWait, site) { Resource = semaphore, Timeout = Check(timeout) };

    /// <summary>
    /// <c>SemaphoreSlim.WaitAsync</c>. It never blocks, so it is always enabled: it takes a free permit,
    /// or else it is busy and <paramref name="waiter"/> joins the semaphore's queue of async waiters.
    /// </summary>
    public static Operation SemaphoreWaitAsync(SemaphoreState semaphore, object waiter, string site) =>
        new(EventKind.SWaitAsync, site) { Resource = semaphore, Waiter = waiter };

    /// <summary><c>task.Wait</c>, <c>task.Result</c> or an awaiter's <c>GetResult</c> on a task that isn't complete.</summary>
    public static Operation TaskWait(TaskState task, int timeout, string site) =>
        new(EventKind.TWait, site) { Resource = task, Timeout = Check(timeout) };

    /// <summary><c>Task.WaitAll</c>: enabled once every task is complete.</summary>
    public static Operation TaskWaitAll(IReadOnlyList<TaskState> tasks, int timeout, string site) =>
        new(EventKind.TWaitAll, site) { Tasks = NotEmpty(tasks), Timeout = Check(timeout) };

    /// <summary><c>Task.WaitAny</c>: enabled once any task is complete; it returns the first complete one's index.</summary>
    public static Operation TaskWaitAny(IReadOnlyList<TaskState> tasks, int timeout, string site) =>
        new(EventKind.TWaitAny, site) { Tasks = NotEmpty(tasks), Timeout = Check(timeout) };

    private static IReadOnlyList<TaskState> NotEmpty(IReadOnlyList<TaskState> tasks) =>
        tasks.Count > 0 ? tasks.ToArray() : throw new ArgumentException("at least one task is needed", nameof(tasks));

    public static Operation RwEnter(RwLockState rwLock, RwMode mode, int timeout, string site) =>
        new(RwEnterKind(mode), site) { Resource = rwLock, Mode = mode, Timeout = Check(timeout) };

    public static Operation EventWait(EventState manualResetEvent, int timeout, string site) =>
        new(EventKind.EWait, site) { Resource = manualResetEvent, Timeout = Check(timeout) };

    /// <summary>
    /// <c>Thread.Sleep</c>. It goes ahead only when its deadline is the earliest; <c>Sleep(0)</c> and
    /// <c>Thread.Yield</c> are a sleep of 0 ms, a plain scheduling point. An infinite sleep never ends.
    /// </summary>
    public static Operation Sleep(int milliseconds, string site) =>
        new(EventKind.Sleep, site) { Timeout = Check(milliseconds) };

    public static Operation VolatileRead(string field, int? objectId, string site) =>
        new(EventKind.VRead, site) { Field = field, ObjectId = objectId };

    public static Operation VolatileWrite(string field, int? objectId, string site) =>
        new(EventKind.VWrite, site) { Field = field, ObjectId = objectId };

    public static Operation Atomic(string field, string site) =>
        new(EventKind.Atomic, site) { Field = field };

    internal static Operation Wake(MonitorState monitor, int timeout, string site) =>
        new(EventKind.Wake, site) { Resource = monitor, Timeout = Check(timeout) };

    private static int Check(int timeout) =>
        timeout >= System.Threading.Timeout.Infinite
            ? timeout
            : throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "a timeout is -1 (infinite) or at least 0 ms");

    internal static EventKind RwEnterKind(RwMode mode) => mode switch
    {
        RwMode.Read => EventKind.REnter,
        RwMode.Upgradeable => EventKind.UEnter,
        RwMode.Write => EventKind.WEnter,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    internal static EventKind RwExitKind(RwMode mode) => mode switch
    {
        RwMode.Read => EventKind.RExit,
        RwMode.Upgradeable => EventKind.UExit,
        RwMode.Write => EventKind.WExit,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>The target column of the log line this operation produces, before it runs.</summary>
    internal string Target => this switch
    {
        { Tasks: { } tasks } => string.Join(' ', tasks.Select(t => t.Name)),
        { Resource: { } r } => r.Name,
        { Kind: EventKind.Sleep, Timed: false } => "infinite",
        { Kind: EventKind.Sleep } => LogText.Int(Timeout) + "ms",
        { Thread: { } t } => t.Name,
        { Field: { } f, ObjectId: int id } => $"{f} {ObjectName(id)}",
        { Field: { } f } => f,
        _ => "",
    };

    internal static string ObjectName(int id) => "@" + LogText.Int(id);
}
