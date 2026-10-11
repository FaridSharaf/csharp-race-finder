namespace RaceFinder.Runtime;

/// <summary>
/// The task scheduler of one run. Every managed thread's body runs as a task on it, so it is
/// <see cref="TaskScheduler.Current"/> everywhere in the run, and <c>StartNew</c>, <c>ContinueWith</c>,
/// <c>Task.Yield</c> and <c>await</c> continuations all come here without a hook.
/// <list type="bullet">
/// <item>A queued task gets a managed thread of its own, which runs it once the scheduler picks it.</item>
/// <item>When the framework may run a continuation inline on the thread that completed its task, the
/// strategy decides, so both orders get tried.</item>
/// </list>
/// </summary>
internal sealed class RunTaskScheduler(Scheduler run) : TaskScheduler
{
    // The task this thread has to run in place: a thread body, or a RunSynchronously call.
    [ThreadStatic]
    private static Task? t_inPlace;

    /// <summary>
    /// Runs <paramref name="body"/> as a task on this scheduler, on the calling thread. An exception that
    /// escapes it is thrown again here, with its stack trace kept.
    /// </summary>
    public void RunInPlace(Action body)
    {
        Exception? thrown = null;
        var task = new Task(() =>
        {
            try
            {
                body();
            }
            catch (Exception e)
            {
                thrown = e;
            }
        });

        RunSynchronously(task);
        if (thrown is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(thrown);
        }
    }

    /// <summary><c>task.RunSynchronously()</c> on this scheduler: always in place, never a decision.</summary>
    public void RunSynchronously(Task task)
    {
        var outer = t_inPlace;
        t_inPlace = task;
        try
        {
            task.RunSynchronously(this);
        }
        finally
        {
            t_inPlace = outer;
        }
    }

    /// <summary>Runs a task on the thread the run gave it.</summary>
    public bool Execute(Task task) => TryExecuteTask(task);

    protected override void QueueTask(Task task) => run.QueueTask(task);

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued)
    {
        if (task == t_inPlace)
        {
            return TryExecuteTask(task);
        }

        // A queued task has a thread of its own, which runs it.
        return !taskWasPreviouslyQueued && run.PickInline(task) && TryExecuteTask(task);
    }

    protected override IEnumerable<Task>? GetScheduledTasks() => null;
}
