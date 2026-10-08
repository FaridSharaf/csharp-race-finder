namespace RaceFinder.Runtime;

/// <summary>
/// The scheduler's model of a <c>Task</c>. Whether it is complete is read from the real task each time
/// the scheduler asks: every managed thread is paused then, so the answer depends only on the schedule.
/// </summary>
public sealed class TaskState : ResourceState
{
    private readonly Func<bool> _isComplete;

    internal TaskState(int id, Func<bool> isComplete)
        : base(id) => _isComplete = isComplete;

    public bool IsComplete => _isComplete();

    /// <summary>
    /// The managed thread that runs the task, once it was queued to the run's scheduler. Null for a task
    /// that no thread runs, such as one made by an async method or a <c>TaskCompletionSource</c>.
    /// </summary>
    public ManagedThread? Runner { get; internal set; }

    /// <summary>A task is not held: waiting for it waits for its <see cref="Runner"/>.</summary>
    public override string? HeldSince(ManagedThread thread) => null;
}
