namespace RaceFinder.Log;

/// <summary>
/// What happened at one step of a run. In the log each kind is written in upper case,
/// for example <c>MENTER</c> or <c>PULSEALL</c>. Kinds after <see cref="Atomic"/> exist only
/// in version 2 logs and later, and kinds after <see cref="TStop"/> only in version 3 logs.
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

    // Added in log format version 2.
    LEnter,
    LTry,
    LExit,
    SWait,
    SRelease,
    REnter,
    UEnter,
    WEnter,
    RExit,
    UExit,
    WExit,
    EWait,
    ESet,
    EReset,
    Sleep,
    TChange,
    TStop,

    // Added in log format version 3.
    Queue,
    Cont,
    TWait,
    TWaitAll,
    TWaitAny,
    SWaitAsync,
    Post,
    Loop,
}
