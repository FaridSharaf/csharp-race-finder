using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

/// <summary>The model of task waits and of <c>SemaphoreSlim.WaitAsync</c>.</summary>
public class TaskModelTests
{
    private readonly SchedulerModel _model = new();
    private readonly ManagedThread _t0;
    private readonly ManagedThread _t1;
    private readonly ManagedThread _t2;

    public TaskModelTests()
    {
        _t0 = _model.AddThread();
        _t1 = _model.AddThread();
        _t2 = _model.AddThread();
    }

    /// <summary>A stand-in for a real task: complete once <see cref="Done"/> is set.</summary>
    private sealed class FakeTask
    {
        public bool Done { get; set; }
    }

    private TaskState Task(FakeTask task) => _model.TaskOf(task, () => task.Done);

    private Step Go(ManagedThread thread)
    {
        Assert.True(_model.IsEnabled(thread), $"{thread} should be enabled");
        var step = _model.Apply(thread, 1);
        if (step.Completes is { } done)
        {
            _model.Complete(thread, done);
        }

        return step;
    }

    [Fact]
    public void A_task_wait_is_enabled_once_the_task_is_complete()
    {
        var task = new FakeTask();
        _model.Pause(_t0, Operation.TaskWait(Task(task), Timeout.Infinite, "A.Run:3"));

        Assert.False(_model.IsEnabled(_t0));

        task.Done = true;
        var step = Go(_t0);

        Assert.True(step.Result);
        Assert.Equal(new LogEvent(0, EventKind.TWait, "@0", "A.Run:3", Choice.Picked(1)), step.Event);
    }

    [Fact]
    public void A_timed_task_wait_times_out_on_the_virtual_clock()
    {
        _model.Pause(_t0, Operation.TaskWait(Task(new FakeTask()), 250, "A.Run:3"));

        var step = Go(_t0);

        Assert.False(step.Result);
        Assert.Equal(250, _model.Now);
        Assert.Equal(new Choice(Of: 1, Timeout: true, Clock: 250), step.Event.Choice);
    }

    [Fact]
    public void Wait_all_needs_every_task_and_names_them_in_order()
    {
        FakeTask a = new(), b = new();
        _model.Pause(_t0, Operation.TaskWaitAll([Task(a), Task(b)], Timeout.Infinite, "A.Run:4"));

        a.Done = true;
        Assert.False(_model.IsEnabled(_t0));
        b.Done = true;
        var step = Go(_t0);

        Assert.Equal("@0 @1", step.Event.Target);
        Assert.Equal(EventKind.TWaitAll, step.Event.Kind);
    }

    [Fact]
    public void Wait_any_returns_the_first_complete_task_in_its_list()
    {
        FakeTask a = new(), b = new(), c = new();
        _model.Pause(_t0, Operation.TaskWaitAny([Task(a), Task(b), Task(c)], Timeout.Infinite, "A.Run:5"));

        Assert.False(_model.IsEnabled(_t0));
        c.Done = true;
        b.Done = true;
        var step = Go(_t0);

        Assert.Equal(1, step.Index);
        Assert.Equal(new Choice(Of: 1, Index: 1), step.Event.Choice);
    }

    [Fact]
    public void Wait_any_that_times_out_has_no_index()
    {
        _model.Pause(_t0, Operation.TaskWaitAny([Task(new FakeTask())], 10, "A.Run:5"));

        var step = Go(_t0);

        Assert.False(step.Result);
        Assert.Null(step.Index);
        Assert.Null(step.Event.Choice.Index);
    }

    [Fact]
    public void Task_waits_need_at_least_one_task()
    {
        Assert.Throws<ArgumentException>(() => Operation.TaskWaitAll([], Timeout.Infinite, "A.Run:1"));
        Assert.Throws<ArgumentException>(() => Operation.TaskWaitAny([], Timeout.Infinite, "A.Run:1"));
    }

    [Fact]
    public void A_task_is_read_each_time_but_modeled_once()
    {
        var task = new FakeTask();

        Assert.Same(Task(task), _model.TaskOf(task, () => true));
        Assert.False(Task(task).IsComplete);
        Assert.Null(Task(task).Runner);
    }

    private readonly object _semaphore = new();

    private SemaphoreState Semaphore(int count = 0) => _model.SemaphoreOf(_semaphore, count);

    private Step WaitAsync(ManagedThread thread, object token, int count = 0)
    {
        _model.Pause(thread, Operation.SemaphoreWaitAsync(Semaphore(count), token, "A.Take:" + thread.Id));
        return Go(thread);
    }

    [Fact]
    public void Wait_async_with_a_free_permit_takes_it()
    {
        var step = WaitAsync(_t1, new object(), count: 1);

        Assert.True(step.Result);
        Assert.Equal(new LogEvent(1, EventKind.SWaitAsync, "@0", "A.Take:1", Choice.Picked(1)), step.Event);
        Assert.Equal(0, Semaphore().Count);
        Assert.Equal(1, Semaphore().PermitsOf(_t1));
        Assert.Empty(Semaphore().AsyncWaiters);
    }

    [Fact]
    public void Wait_async_without_a_permit_is_busy_and_queues()
    {
        var token = new object();

        var step = WaitAsync(_t1, token);

        Assert.False(step.Result);
        Assert.Null(step.Completes);
        Assert.True(step.Event.Choice.Busy);
        Assert.Equal(new AsyncWaiter(token, _t1, "A.Take:1"), Assert.Single(Semaphore().AsyncWaiters));
    }

    [Fact]
    public void A_release_serves_async_waiters_oldest_first()
    {
        object first = new(), second = new();
        WaitAsync(_t1, first);
        WaitAsync(_t2, second);

        _model.SemaphoreRelease(_t0, _semaphore, 0, 1, "A.Give:1");
        var served = _model.ServeAsyncWaiters(_semaphore, 0);

        Assert.Equal(first, Assert.Single(served).Token);
        Assert.Equal(0, Semaphore().Count);
        Assert.Equal(1, Semaphore().PermitsOf(_t1));
        Assert.Equal(second, Assert.Single(Semaphore().AsyncWaiters).Token);
    }

    [Fact]
    public void A_release_serves_as_many_async_waiters_as_it_has_permits()
    {
        WaitAsync(_t1, new object());
        WaitAsync(_t2, new object());

        _model.SemaphoreRelease(_t0, _semaphore, 0, 3, "A.Give:1");

        Assert.Equal(2, _model.ServeAsyncWaiters(_semaphore, 0).Count);
        Assert.Equal(1, Semaphore().Count);
        Assert.Empty(Semaphore().AsyncWaiters);
    }

    [Fact]
    public void A_blocked_thread_gets_a_released_permit_before_an_async_waiter()
    {
        WaitAsync(_t1, new object());
        _model.Pause(_t2, Operation.SemaphoreWait(Semaphore(), Timeout.Infinite, "A.Take:2"));

        _model.SemaphoreRelease(_t0, _semaphore, 0, 1, "A.Give:1");

        Assert.Empty(_model.ServeAsyncWaiters(_semaphore, 0));
        Assert.True(_model.IsEnabled(_t2));
        Assert.Single(Semaphore().AsyncWaiters);
    }

    [Fact]
    public void A_timed_out_async_waiter_leaves_the_queue_unless_it_was_served()
    {
        object late = new(), served = new();
        WaitAsync(_t1, served);
        WaitAsync(_t2, late);
        _model.SemaphoreRelease(_t0, _semaphore, 0, 1, "A.Give:1");
        _model.ServeAsyncWaiters(_semaphore, 0);

        Assert.False(_model.AsyncWaitTimedOut(_semaphore, 0, served));
        Assert.True(_model.AsyncWaitTimedOut(_semaphore, 0, late));
        Assert.Empty(Semaphore().AsyncWaiters);
    }
}
