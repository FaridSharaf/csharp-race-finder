using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Runtime;

/// <summary>The run's task scheduler: every thread runs inside it, queued tasks get threads, inlining is a decision.</summary>
public class TaskSchedulerTests
{
    private sealed class Program(Action run) : IConcurrentProgram
    {
        public void Run() => run();
    }

    private static RunReport Run(Action body, int seed = 1) =>
        Scheduler.Run(() => new Program(body), new RandomStrategy(seed));

    private static IEnumerable<RunReport> Seeds(Action body, int count = 40) =>
        Enumerable.Range(0, count).Select(seed => Run(body, seed));

    private static void Pass(RunReport report) => Assert.True(report.Outcome == Outcome.Pass, $"{report.Outcome.Kind} {report.Outcome.ExceptionType} {report.Outcome.Message}");

    [Fact]
    public void Every_managed_thread_runs_inside_the_runs_scheduler()
    {
        TaskScheduler? onT0 = null, onT1 = null;
        int? idOnT0 = null;

        var report = Run(() =>
        {
            onT0 = TaskScheduler.Current;
            idOnT0 = Task.CurrentId;
            H.Join(H.Start(() => onT1 = TaskScheduler.Current, "Run:2"));
        });

        Pass(report);
        Assert.NotNull(onT0);
        Assert.NotEqual(TaskScheduler.Default, onT0);
        Assert.Same(onT0, onT1);
        Assert.NotNull(idOnT0);
        Assert.Equal(TaskScheduler.Default, TaskScheduler.Current);
    }

    [Fact]
    public void A_started_task_gets_a_thread_of_its_own()
    {
        var ranOn = -1;

        var report = Run(() => Task.Factory.StartNew(() => ranOn = Environment.CurrentManagedThreadId));

        Pass(report);
        var queue = Assert.Single(report.Events, e => e.Kind == EventKind.Queue);
        Assert.Equal(0, queue.Thread);
        Assert.Equal("T1 task @0", queue.Target);
        Assert.Contains(typeof(TaskSchedulerTests).FullName!, queue.Site);
        Assert.Contains(report.Events, e => e is { Thread: 1, Kind: EventKind.Begin });
        Assert.Contains(report.Events, e => e is { Thread: 1, Kind: EventKind.End });
        Assert.NotEqual(-1, ranOn);
    }

    [Fact]
    public void When_a_started_task_runs_is_a_decision()
    {
        var orders = Seeds(() =>
        {
            Task.Factory.StartNew(() => Hooks.Atomic("log", "Task:1"));
            Hooks.Atomic("log", "Run:1");
        }).Select(r => string.Join(",", r.Events.Where(e => e.Kind == EventKind.Atomic).Select(e => e.Thread))).ToHashSet();

        Assert.Equal(["0,1", "1,0"], orders.Order());
    }

    [Fact]
    public void A_synchronous_continuation_runs_inline_or_on_a_thread_of_its_own()
    {
        var answers = new HashSet<bool>();
        foreach (var report in Seeds(() =>
        {
            var source = new TaskCompletionSource();
            source.Task.ContinueWith(_ => Hooks.Atomic("c", "Cont:1"), TaskContinuationOptions.ExecuteSynchronously);
            source.SetResult();
        }))
        {
            Pass(report);
            var cont = Assert.Single(report.Events, e => e.Kind == EventKind.Cont);
            var inline = cont.Choice.Inline!.Value;
            answers.Add(inline);
            var atomic = Assert.Single(report.Events, e => e.Kind == EventKind.Atomic);
            Assert.Equal(inline ? 0 : 1, atomic.Thread);
            Assert.Equal(inline ? 0 : 1, report.Events.Count(e => e.Kind == EventKind.Queue));
        }

        Assert.Equal([false, true], answers.Order());
    }

    [Fact]
    public void An_await_continuation_comes_back_through_the_runs_scheduler()
    {
        var answers = new HashSet<bool>();
        foreach (var report in Seeds(() =>
        {
            var source = new TaskCompletionSource();
            Awaits(source.Task);
            source.SetResult();
        }))
        {
            Pass(report);
            answers.Add(Assert.Single(report.Events, e => e.Kind == EventKind.Cont).Choice.Inline!.Value);
        }

        Assert.Equal([false, true], answers.Order());

        static async void Awaits(Task task)
        {
            await task;
            Hooks.Atomic("after", "Awaits:2");
        }
    }

    [Fact]
    public void Continuations_that_must_run_asynchronously_are_never_inlined()
    {
        foreach (var report in Seeds(() =>
        {
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Task.ContinueWith(_ => Hooks.Atomic("c", "Cont:1"), TaskContinuationOptions.ExecuteSynchronously);
            source.SetResult();
        }, count: 10))
        {
            Pass(report);
            Assert.DoesNotContain(report.Events, e => e.Kind == EventKind.Cont);
            Assert.Equal(1, Assert.Single(report.Events, e => e.Kind == EventKind.Atomic).Thread);
        }
    }

    [Fact]
    public void Task_yield_queues_the_rest_of_the_method()
    {
        var report = Run(() => Yields());

        Pass(report);
        Assert.Single(report.Events, e => e.Kind == EventKind.Queue);
        Assert.Equal(1, Assert.Single(report.Events, e => e.Kind == EventKind.Atomic).Thread);

        static async void Yields()
        {
            await Task.Yield();
            Hooks.Atomic("after", "Yields:2");
        }
    }

    [Fact]
    public void An_exception_in_a_task_stays_in_the_task()
    {
        Task? task = null;

        var report = Run(() => task = Task.Factory.StartNew(() => throw new InvalidOperationException("kept")));

        Pass(report);
        Assert.True(task!.IsFaulted);
    }

    [Fact]
    public void An_exception_on_a_thread_is_still_reported_where_it_was_thrown()
    {
        var report = Run(() => Throws());

        Assert.Equal(OutcomeKind.FailException, report.Outcome.Kind);
        Assert.Equal(typeof(InvalidOperationException).FullName, report.Outcome.ExceptionType);
        Assert.StartsWith(typeof(TaskSchedulerTests).FullName + ".", report.Outcome.Site);

        static void Throws() => throw new InvalidOperationException("reported");
    }

    [Fact]
    public void A_run_with_tasks_replays_exactly()
    {
        Action body = () =>
        {
            var source = new TaskCompletionSource();
            source.Task.ContinueWith(_ => Hooks.Atomic("c", "Cont:1"), TaskContinuationOptions.ExecuteSynchronously);
            Task.Factory.StartNew(() => Hooks.Atomic("t", "Task:1"));
            source.SetResult();
            Hooks.Atomic("main", "Run:4");
        };

        foreach (var seed in Enumerable.Range(0, 10))
        {
            var first = Run(body, seed);
            var again = Scheduler.Run(() => new Program(body), new ReplayStrategy(first.Events));

            Pass(again);
            Assert.Equal(first.Events, again.Events);
        }
    }
}
