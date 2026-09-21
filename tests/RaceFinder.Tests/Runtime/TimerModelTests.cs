using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

/// <summary>Timers in the model: due times, Change and Dispose, and runs that only timers keep going.</summary>
public class TimerModelTests
{
    private readonly SchedulerModel _model = new();
    private readonly ManagedThread _main;
    private readonly object _timerObject = new();

    public TimerModelTests() => _main = _model.AddThread();

    /// <summary>Makes a timer from T0 and pauses its thread at the first firing, as the runtime does.</summary>
    private (TimerState Timer, ManagedThread Thread) MakeTimer(int dueTime, int period)
    {
        var timer = _model.TimerOf(_timerObject, dueTime, period);
        _model.Pause(_main, Operation.TimerStart(timer, "Main:1"));
        var step = _model.Apply(_main, 1);
        _model.Pause(step.Started!, Operation.TimerWait(timer, "Main:1"));
        return (timer, step.Started!);
    }

    [Fact]
    public void A_timer_thread_waits_until_the_due_time()
    {
        var (timer, thread) = MakeTimer(100, Timeout.Infinite);

        Assert.True(thread.IsTimer);
        Assert.Same(thread, timer.Thread);
        Assert.Equal(100, thread.Deadline);
        _model.Pause(_main, Operation.Sleep(200, "Main:2"));
        Assert.Equal([thread], _model.Enabled());

        var fire = _model.Apply(thread, 1);

        Assert.True(fire.Result);
        Assert.Equal(100, _model.Now);
        Assert.Equal(new LogEvent(1, EventKind.Sleep, "@0", "Main:1", new Choice(Of: 1, Clock: 100)), fire.Event);
    }

    [Fact]
    public void A_one_shot_timer_is_not_due_after_it_fired()
    {
        var (timer, thread) = MakeTimer(10, Timeout.Infinite);
        _model.Apply(thread, 1);

        _model.Pause(thread, Operation.TimerWait(timer, "Main:1"));

        Assert.Null(thread.Deadline);
        Assert.False(_model.IsEnabled(thread));
    }

    [Fact]
    public void A_periodic_timer_is_due_one_period_after_its_callback_returns()
    {
        var (timer, thread) = MakeTimer(10, 25);
        _model.Apply(thread, 1);

        _model.Pause(thread, Operation.TimerWait(timer, "Main:1"));

        Assert.Equal(35, thread.Deadline);
    }

    [Fact]
    public void Change_moves_a_waiting_timer_and_is_logged()
    {
        var (_, thread) = MakeTimer(Timeout.Infinite, Timeout.Infinite);
        Assert.Null(thread.Deadline);

        var change = _model.TimerChange(_main, _timerObject, 40, 10, "Main:2");

        Assert.Equal(40, thread.Deadline);
        Assert.Equal((0, EventKind.TChange, "@0 due 40ms every 10ms", "Main:2"), (change.Thread, change.Kind, change.Target, change.Site));
        Assert.Equal("@0 stopped", _model.TimerChange(_main, _timerObject, Timeout.Infinite, 10, "Main:3").Target);
        Assert.Null(thread.Deadline);
    }

    [Fact]
    public void A_change_from_the_callback_wins_over_the_period()
    {
        var (timer, thread) = MakeTimer(10, 100);
        _model.Apply(thread, 1);

        _model.TimerChange(thread, _timerObject, 5, Timeout.Infinite, "Callback:1");
        _model.Pause(thread, Operation.TimerWait(timer, "Main:1"));

        Assert.Equal(15, thread.Deadline);
    }

    [Fact]
    public void A_disposed_timer_lets_its_thread_end()
    {
        var (_, thread) = MakeTimer(Timeout.Infinite, Timeout.Infinite);

        var stop = _model.TimerStop(_main, _timerObject, "Main:2");

        Assert.Equal(EventKind.TStop, stop.Kind);
        Assert.True(_model.IsEnabled(thread));
        var step = _model.Apply(thread, 1);
        Assert.False(step.Result);
        Assert.Null(step.Event.Choice!.Clock);
        Assert.Equal("@0 stopped", _model.TimerChange(_main, _timerObject, 10, 0, "Main:3").Target);
    }

    [Fact]
    public void Only_timer_threads_left_means_the_run_is_over()
    {
        var (_, thread) = MakeTimer(10, 10);

        Assert.False(_model.IsOver);
        _model.End(_main);

        Assert.True(_model.IsOver);
        Assert.False(_model.AllEnded);
        Assert.False(thread.Ended);
    }
}
