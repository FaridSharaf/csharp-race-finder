using RaceFinder.Log;
using RaceFinder.Programs.RewriteChecks;
using RaceFinder.Runtime;

namespace RaceFinder.Tests.Rewriter;

/// <summary>The new primitives, sleeps and clocks, through the rewriter and the hooks.</summary>
public class PrimitiveRewriteTests
{
    private const string Checks = "RaceFinder.Programs.RewriteChecks.";

    private static RunReport Run(Func<IConcurrentProgram> factory, int seed) =>
        Scheduler.Run(factory, new RandomStrategy(seed));

    private static (int Seed, RunReport Report) Find(Func<IConcurrentProgram> factory, OutcomeKind kind, int maxSeeds = 2000)
    {
        for (var seed = 0; seed < maxSeeds; seed++)
        {
            var report = Run(factory, seed);
            Assert.True(report.Outcome.Kind != OutcomeKind.ToolError, $"seed {seed}: {report.Outcome}");
            if (report.Outcome.Kind == kind)
            {
                return (seed, report);
            }
        }

        Assert.Fail($"no {kind} in {maxSeeds} seeds");
        return default;
    }

    private static List<RunReport> AlwaysPasses(Func<IConcurrentProgram> factory, int seeds = 300)
    {
        var reports = new List<RunReport>();
        for (var seed = 0; seed < seeds; seed++)
        {
            var report = Run(factory, seed);
            Assert.True(report.Outcome == Outcome.Pass, $"seed {seed}: {report.Outcome}");
            reports.Add(report);
        }

        return reports;
    }

    private static List<EventKind> Kinds(RunReport report) => report.Events.Select(e => e.Kind).ToList();

    [Fact]
    public void Lock_scopes_enter_and_exit_like_lock_statements()
    {
        var reports = AlwaysPasses(() => new LockTypeCounter());

        var kinds = Kinds(reports[0]);
        Assert.Equal(2, kinds.Count(k => k == EventKind.LEnter));
        Assert.Contains(EventKind.LTry, kinds);
        Assert.Equal(kinds.Count(k => k == EventKind.LEnter) + reports[0].Events.Count(e => e.Kind == EventKind.LTry && e.Choice?.Busy != true), kinds.Count(k => k == EventKind.LExit));
        Assert.Contains(reports, r => r.Events.Any(e => e.Kind == EventKind.LTry && e.Choice?.Busy == true));
        Assert.All(reports[0].Events.Where(e => e.Kind == EventKind.LExit), e => Assert.StartsWith(Checks + "LockTypeCounter.", e.Site));
    }

    [Fact]
    public void A_lock_split_in_two_can_lose_an_update()
    {
        var (_, report) = Find(() => new SplitLockTypeCounter(), OutcomeKind.FailException);

        Assert.Equal("count is 1, expected 2", report.Outcome.Message);
    }

    [Fact]
    public void A_semaphore_with_one_permit_works_as_a_lock()
    {
        var reports = AlwaysPasses(() => new SemaphoreCounter());

        var kinds = Kinds(reports[0]);
        Assert.Equal(2, kinds.Count(k => k == EventKind.SWait));
        Assert.Equal(2, kinds.Count(k => k == EventKind.SRelease));
    }

    [Fact]
    public void An_empty_semaphore_waits_for_releases() => AlwaysPasses(() => new SemaphoreSignal());

    [Fact]
    public void A_timed_semaphore_wait_can_time_out_on_the_virtual_clock()
    {
        var (_, report) = Find(() => new SemaphoreTimeout(), OutcomeKind.FailException);

        Assert.Equal("the wait timed out", report.Outcome.Message);
        Assert.Contains(report.Events, e => e.Kind == EventKind.SWait && e.Choice is { Timeout: true, Clock: 100 });
    }

    [Fact]
    public void Reader_writer_modes_keep_the_count_right()
    {
        var reports = AlwaysPasses(() => new RwLockCounter());

        var kinds = Kinds(reports[0]);
        Assert.Contains(EventKind.REnter, kinds);
        Assert.Contains(EventKind.UEnter, kinds);
        Assert.Equal(2, kinds.Count(k => k == EventKind.WEnter));
        Assert.Equal(2, kinds.Count(k => k == EventKind.WExit));
    }

    [Fact]
    public void A_read_then_a_separate_write_can_lose_an_update()
    {
        var (_, report) = Find(() => new RwLockLostUpdate(), OutcomeKind.FailException);

        Assert.Equal("count is 1, expected 2", report.Outcome.Message);
    }

    [Fact]
    public void An_event_hands_over_a_value()
    {
        var reports = AlwaysPasses(() => new EventHandshake());

        var kinds = Kinds(reports[0]);
        Assert.Contains(EventKind.ESet, kinds);
        Assert.Contains(EventKind.EReset, kinds);
        Assert.Equal(2, kinds.Count(k => k == EventKind.EWait));
    }

    [Fact]
    public void An_ignored_event_timeout_is_found()
    {
        var (_, report) = Find(() => new EventTimeoutIgnored(), OutcomeKind.FailException);

        Assert.Equal("value is 0, expected 42", report.Outcome.Message);
        Assert.Contains(report.Events, e => e.Kind == EventKind.EWait && e.Choice is { Timeout: true, Clock: 50 });
    }

    [Fact]
    public void Sleeps_move_every_clock_by_the_time_slept()
    {
        var reports = AlwaysPasses(() => new VirtualSleeps(), seeds: 100);

        var sleeps = reports[0].Events.Where(e => e.Kind == EventKind.Sleep).ToList();
        Assert.Equal(["1000ms", "300ms"], sleeps.Select(e => e.Target).Order(StringComparer.Ordinal));
        Assert.All(reports, r => Assert.InRange(r.Events.Where(e => e.Choice?.Clock is not null).Max(e => e.Choice!.Clock!.Value), 1000, 1300));
        Assert.Contains(reports, r => r.Events.Any(e => e.Choice?.Clock == 1300));
    }

    [Fact]
    public void A_yield_is_a_scheduling_point()
    {
        var reports = AlwaysPasses(() => new YieldSpin());

        Assert.Contains(reports, r => r.Events.Any(e => e.Kind == EventKind.Sleep && e.Target == "0ms"));
    }

    [Fact]
    public void An_unsupported_call_is_a_tool_error_that_names_it()
    {
        var report = Run(() => new UsesWaitAsync(), 1);

        Assert.Equal(OutcomeKind.ToolError, report.Outcome.Kind);
        Assert.Contains("T0 calls SemaphoreSlim.WaitAsync at " + Checks + "UsesWaitAsync.Run:", report.Outcome.Message);
    }

    [Fact]
    public void The_real_primitives_still_throw_where_they_would() => AlwaysPasses(() => new PrimitiveEdgeCases(), seeds: 50);

    [Fact]
    public void A_wait_handle_is_a_tool_error_that_names_it()
    {
        var report = Run(() => new UsesAutoResetEvent(), 1);

        Assert.Equal(OutcomeKind.ToolError, report.Outcome.Kind);
        Assert.Contains("T0 calls WaitHandle.WaitOne at " + Checks + "UsesAutoResetEvent.Run:", report.Outcome.Message);
    }

    [Fact]
    public void The_new_hooks_pass_through_outside_a_run()
    {
        new LockTypeCounter().Run();
        new SemaphoreCounter().Run();
        new SemaphoreSignal().Run();
        new RwLockCounter().Run();
        new EventHandshake().Run();
        new YieldSpin().Run();
        new UsesWaitAsync().Run();
        new UsesAutoResetEvent().Run();
        new PrimitiveEdgeCases().Run();

        var start = DateTime.UtcNow;
        Assert.True(start > Hooks.VirtualEpoch.AddYears(-50), "outside a run the clock is the real one");
    }

    [Fact]
    public void Runs_with_the_new_primitives_replay()
    {
        foreach (var factory in new Func<IConcurrentProgram>[] { () => new SplitLockTypeCounter(), () => new SemaphoreTimeout(), () => new RwLockLostUpdate(), () => new EventTimeoutIgnored() })
        {
            var (_, report) = Find(factory, OutcomeKind.FailException);
            var replayed = Scheduler.Run(factory, new ReplayStrategy(report.Events));

            Assert.Equal(report.Outcome.Kind, replayed.Outcome.Kind);
            Assert.Equal(report.Events, replayed.Events);
        }
    }
}

/// <summary>What the rewriter did to the calls in RaceFinder.Programs.dll.</summary>
public class PrimitiveRewriteCallTests
{
    private static List<Mono.Cecil.MethodReference> Calls()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(LockTypeCounter).Assembly.Location);
        return module.Types.SelectMany(t => t.NestedTypes.Prepend(t))
            .SelectMany(t => t.Methods)
            .Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions)
            .Select(i => i.Operand)
            .OfType<Mono.Cecil.MethodReference>()
            .ToList();
    }

    [Theory]
    [InlineData("System.Threading.Lock", "EnterScope")]
    [InlineData("System.Threading.Lock", "Enter")]
    [InlineData("System.Threading.Lock", "TryEnter")]
    [InlineData("System.Threading.Lock", "Exit")]
    [InlineData("System.Threading.Lock/Scope", "Dispose")]
    [InlineData("System.Threading.SemaphoreSlim", "Release")]
    [InlineData("System.Threading.ReaderWriterLockSlim", "EnterUpgradeableReadLock")]
    [InlineData("System.Threading.ReaderWriterLockSlim", "TryEnterWriteLock")]
    [InlineData("System.Threading.ManualResetEventSlim", "Set")]
    [InlineData("System.Threading.Thread", "Sleep")]
    [InlineData("System.Threading.Thread", "Yield")]
    [InlineData("System.DateTime", "get_UtcNow")]
    [InlineData("System.DateTimeOffset", "get_UtcNow")]
    [InlineData("System.Environment", "get_TickCount64")]
    [InlineData("System.Diagnostics.Stopwatch", "GetTimestamp")]
    [InlineData("System.Diagnostics.Stopwatch", "StartNew")]
    [InlineData("System.Diagnostics.Stopwatch", "get_Elapsed")]
    [InlineData("System.Diagnostics.Stopwatch", "get_IsRunning")]
    public void No_call_is_left_to(string type, string member)
    {
        var calls = Calls();

        Assert.DoesNotContain(calls, c => c.DeclaringType.FullName == type && c.Name == member);
        Assert.Contains(calls, c => c.DeclaringType.FullName == global::RaceFinder.Rewriter.HookSet.HooksType);
    }

    [Fact]
    public void A_struct_instance_is_passed_to_its_hook_by_ref()
    {
        var disposes = Calls().Where(c => c.Name == "LockScopeDispose").ToList();

        Assert.NotEmpty(disposes);
        Assert.All(disposes, d => Assert.Equal("System.Threading.Lock/Scope&", d.Parameters[0].ParameterType.FullName));
    }

    [Fact]
    public void An_unsupported_call_stays_behind_its_marker()
    {
        var calls = Calls();
        var waitAsync = calls.FindIndex(c => c.DeclaringType.FullName == "System.Threading.SemaphoreSlim" && c.Name == "WaitAsync");

        Assert.True(waitAsync > 0, "the WaitAsync call is gone");
        Assert.Equal("Unsupported", calls[waitAsync - 1].Name);
    }

    [Theory]
    [InlineData("System.Threading.SemaphoreSlim", "WaitAsync", "SemaphoreSlim.WaitAsync")]
    [InlineData("System.Threading.ManualResetEventSlim", "get_WaitHandle", "ManualResetEventSlim.WaitHandle")]
    [InlineData("System.Threading.Tasks.Task", "Run", "Task.Run")]
    [InlineData("System.Threading.Tasks.Parallel", "For", "Parallel.For")]
    [InlineData("System.Threading.SemaphoreSlim", "Wait", null)]
    [InlineData("System.Threading.Monitor", "Enter", null)]
    public void Unsupported_calls_are_named_by_type_and_member(string type, string member, string? expected)
    {
        using var module = Mono.Cecil.ModuleDefinition.CreateModule("Probe", Mono.Cecil.ModuleKind.Dll);
        var declaring = new Mono.Cecil.TypeReference(type[..type.LastIndexOf('.')], type[(type.LastIndexOf('.') + 1)..], module, module.TypeSystem.CoreLibrary);
        var method = new Mono.Cecil.MethodReference(member, module.TypeSystem.Void, declaring);

        Assert.Equal(expected, global::RaceFinder.Rewriter.HookSet.Unsupported(method));
    }

    [Fact]
    public void A_wait_with_a_cancellation_token_is_unsupported()
    {
        using var module = Mono.Cecil.ModuleDefinition.CreateModule("Probe", Mono.Cecil.ModuleKind.Dll);
        var declaring = new Mono.Cecil.TypeReference("System.Threading", "SemaphoreSlim", module, module.TypeSystem.CoreLibrary);
        var token = new Mono.Cecil.TypeReference("System.Threading", "CancellationToken", module, module.TypeSystem.CoreLibrary) { IsValueType = true };
        var method = new Mono.Cecil.MethodReference("Wait", module.TypeSystem.Void, declaring);
        method.Parameters.Add(new Mono.Cecil.ParameterDefinition(token));

        Assert.Equal("SemaphoreSlim.Wait", global::RaceFinder.Rewriter.HookSet.Unsupported(method));
    }
}
