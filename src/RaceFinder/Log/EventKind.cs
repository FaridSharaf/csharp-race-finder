namespace RaceFinder.Log;

/// <summary>
/// What happened at one step of a run. In the log each kind is written in upper case,
/// for example <c>MENTER</c> or <c>PULSEALL</c>.
/// </summary>
public enum EventKind
{
    Begin,
    End,
    Start,
    Join,
    MEnter,
    MTry,
    MExit,
    Wait,
    Wake,
    Pulse,
    PulseAll,
    VRead,
    VWrite,
    Atomic,
}
