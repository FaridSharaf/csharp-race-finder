namespace RaceFinder.Runtime;

/// <summary>The scheduler's model of a <c>ManualResetEventSlim</c>: set or not.</summary>
public sealed class EventState : ResourceState
{
    internal EventState(int id, bool isSet)
        : base(id) => IsSet = isSet;

    public bool IsSet { get; private set; }

    /// <summary>Nobody holds an event.</summary>
    public override string? HeldSince(ManagedThread thread) => null;

    internal void Set() => IsSet = true;

    internal void Reset() => IsSet = false;
}
