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

    /// <summary>The thread to join, for JOIN.</summary>
    public ManagedThread? Thread { get; private init; }

    /// <summary>The field for VREAD, VWRITE and ATOMIC.</summary>
    public string? Field { get; private init; }

    /// <summary>The id of the object that owns <see cref="Field"/>, when it is known.</summary>
    public int? ObjectId { get; private init; }

    /// <summary>
    /// An operation with a timeout (WAKE, JOIN, SWAIT, RENTER/UENTER/WENTER, EWAIT): it may go ahead
    /// before the thing it waits for, and then returns false.
    /// </summary>
    public bool Timed { get; private init; }

    public static Operation Begin() => new(EventKind.Begin, "");

    public static Operation Start(string site) => new(EventKind.Start, site);

    public static Operation Join(ManagedThread thread, bool timed, string site) =>
        new(EventKind.Join, site) { Thread = thread, Timed = timed };

    public static Operation Enter(MonitorState monitor, string site) =>
        new(EventKind.MEnter, site) { Resource = monitor };

    public static Operation TryEnter(MonitorState monitor, string site) =>
        new(EventKind.MTry, site) { Resource = monitor };

    /// <summary><c>Lock.Enter</c> or <c>Lock.EnterScope</c>.</summary>
    public static Operation LockEnter(MonitorState lockState, string site) =>
        new(EventKind.LEnter, site) { Resource = lockState };

    /// <summary>Any <c>Lock.TryEnter</c>: always enabled, and busy if another thread owns the lock.</summary>
    public static Operation LockTry(MonitorState lockState, string site) =>
        new(EventKind.LTry, site) { Resource = lockState };

    public static Operation SemaphoreWait(SemaphoreState semaphore, bool timed, string site) =>
        new(EventKind.SWait, site) { Resource = semaphore, Timed = timed };

    public static Operation RwEnter(RwLockState rwLock, RwMode mode, bool timed, string site) =>
        new(RwEnterKind(mode), site) { Resource = rwLock, Mode = mode, Timed = timed };

    public static Operation EventWait(EventState manualResetEvent, bool timed, string site) =>
        new(EventKind.EWait, site) { Resource = manualResetEvent, Timed = timed };

    public static Operation VolatileRead(string field, int? objectId, string site) =>
        new(EventKind.VRead, site) { Field = field, ObjectId = objectId };

    public static Operation VolatileWrite(string field, int? objectId, string site) =>
        new(EventKind.VWrite, site) { Field = field, ObjectId = objectId };

    public static Operation Atomic(string field, string site) =>
        new(EventKind.Atomic, site) { Field = field };

    internal static Operation Wake(MonitorState monitor, bool timed, string site) =>
        new(EventKind.Wake, site) { Resource = monitor, Timed = timed };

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
        { Resource: { } r } => r.Name,
        { Thread: { } t } => t.Name,
        { Field: { } f, ObjectId: int id } => $"{f} {ObjectName(id)}",
        { Field: { } f } => f,
        _ => "",
    };

    internal static string ObjectName(int id) => "@" + LogText.Int(id);
}
