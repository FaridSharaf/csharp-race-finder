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

    /// <summary>The monitor for MENTER, MTRY and WAKE.</summary>
    public MonitorState? Monitor { get; private init; }

    /// <summary>The thread to join, for JOIN.</summary>
    public ManagedThread? Thread { get; private init; }

    /// <summary>The field for VREAD, VWRITE and ATOMIC.</summary>
    public string? Field { get; private init; }

    /// <summary>The id of the object that owns <see cref="Field"/>, when it is known.</summary>
    public int? ObjectId { get; private init; }

    /// <summary>A WAKE or JOIN with a timeout: it may go ahead before the event it waits for.</summary>
    public bool Timed { get; private init; }

    public static Operation Begin() => new(EventKind.Begin, "");

    public static Operation Start(string site) => new(EventKind.Start, site);

    public static Operation Join(ManagedThread thread, bool timed, string site) =>
        new(EventKind.Join, site) { Thread = thread, Timed = timed };

    public static Operation Enter(MonitorState monitor, string site) =>
        new(EventKind.MEnter, site) { Monitor = monitor };

    public static Operation TryEnter(MonitorState monitor, string site) =>
        new(EventKind.MTry, site) { Monitor = monitor };

    public static Operation VolatileRead(string field, int? objectId, string site) =>
        new(EventKind.VRead, site) { Field = field, ObjectId = objectId };

    public static Operation VolatileWrite(string field, int? objectId, string site) =>
        new(EventKind.VWrite, site) { Field = field, ObjectId = objectId };

    public static Operation Atomic(string field, string site) =>
        new(EventKind.Atomic, site) { Field = field };

    internal static Operation Wake(MonitorState monitor, bool timed, string site) =>
        new(EventKind.Wake, site) { Monitor = monitor, Timed = timed };

    /// <summary>The target column of the log line this operation produces, before it runs.</summary>
    internal string Target => this switch
    {
        { Monitor: { } m } => m.Name,
        { Thread: { } t } => t.Name,
        { Field: { } f, ObjectId: int id } => $"{f} {ObjectName(id)}",
        { Field: { } f } => f,
        _ => "",
    };

    internal static string ObjectName(int id) => "@" + LogText.Int(id);
}
