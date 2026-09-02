# Milestone 1 plan: controlled scheduler

> Milestone 2 builds on this design; see [PLAN-M2.md](PLAN-M2.md).

This is the design for Milestone 1 only. It covers a rewriter that routes thread interactions through a scheduler, a scheduler that runs one thread at a time and picks the next one with a seeded `System.Random`, a run log, replay from a log, 10 test programs, and CI. PCT, the other `System.Threading` primitives, virtual time, tasks and async, lock-cycle reports and the viewer come in later milestones and are not designed here.

## Stack and layout

.NET 10 (pinned with `global.json`), C#, xUnit. The only dependency is Mono.Cecil, and only the rewriter uses it. The runtime library that rewritten code calls has no dependencies.

```
global.json
RaceFinder.sln
src/RaceFinder/                 class library, no dependencies
  Finder.cs                     Finder.Explore(...) and Finder.Replay(...), the entry points
  IConcurrentProgram.cs, Check.cs, ExploreOptions.cs, RunResult.cs, Outcome.cs
  Runtime/   Hooks (called by rewritten code), Scheduler, SchedulerModel, ManagedThread, MonitorState,
             IStrategy, RandomStrategy, ReplayStrategy
  Log/       RunLog, LogEvent, LogWriter, LogReader
src/RaceFinder.Rewriter/        console tool, uses Mono.Cecil
  Program.cs                    racefinder-rewrite <assembly.dll>
  AssemblyRewriter.cs, MethodRewriter.cs, Sites.cs
tests/RaceFinder.Programs/      class library: the 10 test programs
  Buggy/, Correct/
tests/RaceFinder.Tests/         xUnit: unit tests and the tests that run the programs
  Golden/                       expected logs for seed 42, one per buggy program
.github/workflows/ci.yml
```

`RaceFinder.Programs.csproj` has an MSBuild target that runs after `Build`. It runs the rewriter on the project's own output (`$(TargetPath)`), so the test project gets the rewritten DLL when it copies its references. The rewriter is added as a project reference with `ReferenceOutputAssembly="false"`, which only makes sure it is built first. `dotnet test` builds everything, rewrites the programs and runs all the tests.

## 1. What the rewriter intercepts

.NET has nothing like `-javaagent`, so the rewriting happens on disk after compiling. `racefinder-rewrite` reads the assembly and its portable PDB with Mono.Cecil, rewrites the methods, and writes both back. Keeping the PDB means line numbers and debugging still work. It adds an `[assembly: RaceFinderRewritten]` attribute, and an assembly that already has it is skipped, so running the rewriter twice changes nothing. Framework assemblies and RaceFinder's own assemblies are never rewritten.

In C#, almost every operation that matters here is a method call. `lock (obj) { ... }` compiles to `Monitor.Enter(obj, ref lockTaken)` inside a `try` and `Monitor.Exit(obj)` in the `finally`. So most of the rewriting is swapping one call for a call to `Hooks` with the same arguments plus a site. The rewriter matches calls by their exact method reference, for example `System.Threading.Monitor::Enter(System.Object, System.Boolean&)`. No class hierarchy checks are needed, because `Monitor`, `Volatile` and `Interlocked` are static classes and `Thread` is sealed.

| IL | Rewritten to | Scheduling point? |
|---|---|---|
| `call Monitor::Enter(...)`, both overloads (what `lock` compiles to) | `Hooks.MonitorEnter(..., site)`: waits for its turn, then calls the real `Enter` | yes |
| `call Monitor::TryEnter(...)`, all overloads | `Hooks.MonitorTryEnter(..., site)` | yes |
| `call Monitor::Exit(object)` | `Hooks.MonitorExit(obj, site)`: real `Exit`, then the model releases | no |
| method with `[MethodImpl(Synchronized)]` | flag cleared; body wrapped in `Monitor.Enter`/`Exit` and `try`/`finally`, then rewritten like a `lock` | as above |
| `call Monitor::Wait(...)`, all overloads | `Hooks.MonitorWait(..., site)` | the wake-up is |
| `call Monitor::Pulse`, `PulseAll` | `Hooks.MonitorPulse(obj, site)`, `Hooks.MonitorPulseAll(obj, site)` | no (the waiter choice is logged) |
| `newobj Thread::.ctor(...)` with a `ThreadStart` or `ParameterizedThreadStart` | `Hooks.NewThread(..., site)`: the same `Thread`, with its delegate wrapped (see section 2) | no |
| `callvirt Thread::Start()`, `Start(object)`, `UnsafeStart(...)` | `Hooks.ThreadStart(thread, ..., site)` | yes |
| `callvirt Thread::Join()`, `Join(int)`, `Join(TimeSpan)` | `Hooks.ThreadJoin(thread, ..., site)` | yes |
| `volatile.` + `ldfld` / `ldsfld` | `Hooks.VolatileRead(obj, field, site)` before the read | yes |
| `volatile.` + `stfld` / `stsfld` | `Hooks.VolatileWrite(obj, field, site)` before the write | yes |
| `call Volatile::Read`, `Volatile::Write` | `Hooks.VolatileRead/Write(null, field, site)` before; the real call stays | yes |
| `call Interlocked::*` (Increment, Add, Exchange, CompareExchange, ...) | `Hooks.Atomic(field, site)` before; the real call stays | yes |
| static constructor (`.cctor`) | body wrapped with `Hooks.CctorEnter()` / `CctorExit()` | no points inside |

**Monitors.** The real `Monitor.Enter` and `Monitor.Exit` still run, inside the hooks. The scheduler keeps its own model of which thread owns each object's monitor and how many times. A thread that wants a monitor stops in `Hooks.MonitorEnter` before the real `Enter`. The scheduler lets it go on only when the model says the monitor is free, or already owned by that thread, so the real `Enter` never blocks. The model releases the monitor after the real `Exit` has run. Real monitors stay because `Monitor.Wait`, `Pulse` and `IsEntered` need a real owner, and they throw `SynchronizationLockException` in the same cases as without the rewriter.
`TryEnter` is a scheduling point that is always enabled. If the model says another thread holds the monitor when it is picked, it returns false. That covers the timed overloads too: "got the lock before the timeout" is the same as being picked after the owner released it.

**Synchronized methods.** `[MethodImpl(MethodImplOptions.Synchronized)]` makes the runtime take the monitor before the method body starts, so there's no place to stop the thread first. The rewriter clears the flag and wraps the body the way `lock` compiles, on `this` (or `typeof(T)` for a static method), calling `Hooks.MonitorEnter` and `Hooks.MonitorExit` directly. Every `ret` becomes a `leave` to one return after the `finally`. The type object comes from `Hooks.TypeFromHandle`, so rewritten code needs no new framework references. Synchronized instance methods on structs are left alone, with a warning.

**Volatile fields.** C# compiles every access to a `volatile` field with the IL `volatile.` prefix, so the rewriter sees it right in the instruction and doesn't need to look anything up. The hook runs before the access and gets the object, or null for a static field or a field of a struct. For `stfld`, the value goes into a new local first, so the object under it on the stack can be passed to the hook. For `Volatile.Read/Write` and `Interlocked` calls, the rewriter takes the field name from the `ldflda` or `ldsflda` that loads the address just before the call. It doesn't know the object there, so the log shows only the field. The address is found by walking back over the straight-line code before the call and counting stack slots. When it isn't a field (a local, an array element) or the walk meets a branch, the target is the call's name, for example `System.Threading.Interlocked.Increment`. For a temp local holding an `stfld` value, the rewriter drops the field type's `modreq(IsVolatile)` and fills in generic arguments.

**Static constructors.** Each `.cctor` body is wrapped in `Hooks.CctorEnter(); try { ... } finally { Hooks.CctorExit(); }`. While a thread is inside one, every hook passes through without stopping. Type initialization holds a runtime lock. If a thread stopped inside it, another thread that touched the same type would block for real, where the scheduler can't see it.

**Sites.** Every hook gets a site string such as `LostUpdate.Increment:17`, built from the PDB sequence point at or before the instruction and loaded with `ldstr`. There's no site table that could get out of step with the code. Compiler-generated methods (lambdas, local functions) show their IL names, for example `<Run>b__3_0`.

**Rewriting rules.**
- Cecil doesn't move a jump, or a `try`/`catch` boundary, that points at an instruction when you insert code in front of that instruction. So the rewriter turns the original instruction into the first new instruction and re-adds the original after the new code. Every jump then lands on the new code.
- New code goes in front of a `volatile.` prefix, never between the prefix and its instruction.
- Each method body runs through `SimplifyMacros()` before rewriting and `OptimizeMacros()` after, so short branches that end up too far are fixed.
- Hook method references are built from the module's own type references (`System.Runtime`). Otherwise the rewritten assembly would pick up a reference to `System.Private.CoreLib`.
- A hook replaces a call when it is named after it and takes the same parameters plus the site, so the table of replacements is read from `Hooks` itself: `Monitor.TryEnter(object, int, ref bool)` becomes `Hooks.MonitorTryEnter(object, int, ref bool, string)`.
- Rewriting is deterministic: the same input gives the same bytes. (The PDB's path is stored in the DLL, so that holds for the same output path.)

**Not intercepted in Milestone 1:** plain (non-volatile) field and array accesses; `System.Threading.Lock`, `SemaphoreSlim`, `ReaderWriterLockSlim`, the event types, `SpinLock`, `Barrier`; `Thread.Sleep`, `Thread.Interrupt`; the thread pool, `Task`, `async`/`await`, `Parallel`, timers.
One effect of this is that a race on plain fields alone can't be found yet. In `_count++` on a plain `int` there is no scheduling point between the read and the write, so the increment always runs as one step. The test programs keep their shared state in `volatile` fields, behind `lock`, or in `Interlocked` calls.

## 2. How a thread hands control to the scheduler

Three roles:

- **Controller.** The thread that calls `Finder.Explore` or `Finder.Replay`, usually the xUnit test thread. It runs the scheduling loop and is never a managed thread.
- **Managed threads.** The program's main thread, `T0`, which the controller creates to run `IConcurrentProgram.Run()`, plus every thread created by `new Thread(...)` in rewritten code and started during the run. Ids are handed out in start order: `T0`, `T1`, `T2`, and so on. A run that follows the same schedule gets the same ids, which isn't true of `ManagedThreadId`.
- **The turn.** At any moment exactly one of them runs: the controller or one managed thread. All the others are blocked inside the runtime.

Each managed thread has a `ManagedThread` (not `ThreadState`, which would clash with `System.Threading.ThreadState`): its id, its `Thread`, its pending operation (kind, target, site), the step it was granted, and whether it has ended. All blocking goes through `Monitor.Wait` and `Monitor.PulseAll` on one lock per run, held by the `Scheduler`, in runtime code that is never rewritten. A run has only a handful of threads, so waking all of them at each handoff costs little, and with one lock the model, the log and the handoff can't get out of step, and the controller never takes a lock the program might hold. Hooks find the current thread's state through a `[ThreadStatic]` field.

**Thread wrapper.** `Hooks.NewThread` creates the same `Thread` the program asked for, but its delegate is wrapped:

```
Begin()                 // register, then pause with pending operation BEGIN
try   { original delegate }
catch { record the exception as a failure, unless it is RunAbortedException }
finally { End() }       // mark ended, log END, wake the controller
```

So the scheduler knows exactly when a thread starts and when it ends. It also catches an exception that would otherwise crash the whole test process, because an unhandled exception on a .NET thread ends the process.

**At a scheduling point** (inside a `Hooks` method, on the managed thread):

1. If no run is active, or the thread is inside a static constructor, do the original operation and return.
2. If a run is active but the thread isn't managed (a thread pool thread, a timer, a finalizer), record a tool error ("unmanaged thread in rewritten code") and pass through.
3. Set the pending operation, give the turn back to the controller, `PulseAll` on the run's lock and wait on it until the controller hands this thread the turn.
4. On waking, take the granted step. If the run is being aborted, throw `RunAbortedException` so the thread unwinds and ends. If not, do the real operation and return.

**The controller loop:**

```
start T0 and wait until it pauses at BEGIN
loop:
  if a failure was recorded (exception in any thread): abort the run
  enabled = paused threads whose pending operation can go ahead, sorted by id
  if enabled is empty:
    if every thread has ended: the run passed, stop
    else: deadlock, abort the run
  if the event count reached MaxSteps: abort the run
  t = strategy.PickThread(enabled)    // seeded Random, or the log when replaying
  apply t's operation to the model (e.g. mark the monitor owned) and log it
  grant t: give it the turn and the step, PulseAll on the lock
  wait on the lock until t pauses again or ends (watchdog: 10 s)
```

**When a pending operation can go ahead:**

| Operation | Enabled when |
|---|---|
| `MENTER m` | `m` is free, or already owned by this thread |
| `MTRY m` | always (returns false if another thread owns `m`) |
| `WAKE m` after a pulse | `m` is free |
| `WAKE m` from a timed wait, not pulsed | `m` is free (the timeout may fire at any step; `Wait` returns false) |
| `WAKE m` from an untimed wait, not pulsed | never, until pulsed |
| `JOIN t` | `t` has ended (a timed join is always enabled, and returns false if `t` hasn't ended) |
| `BEGIN`, `START`, `VREAD`, `VWRITE`, `ATOMIC` | always |

**Start.** The parent's pending operation is `START`. Once it is granted, `Hooks.ThreadStart` gives the child the next id and calls the real `Start()`. The parent then waits on the lock until the child pauses at `BEGIN`. That takes only a moment, since the child has run nothing but the wrapper so far. Waiting here means the child is in the enabled set at the controller's next decision. When the child's own code runs first is a scheduling decision, as with any other operation. A thread that wasn't made through `Hooks.NewThread` (created in code that wasn't rewritten) can't be managed, so starting it during a run is a tool error.

**Wait.** `Hooks.MonitorWait(obj)` runs while the thread has the turn. If `Monitor.IsEntered(obj)` is false, it throws `SynchronizationLockException`, as .NET would. The real `Monitor.Wait` is not called. The hook does what it does, in steps the scheduler controls: it exits the real monitor as many times as the model says the thread entered it, marks the monitor free in the model, adds the thread to the model's wait queue for `obj`, and logs `WAIT`. Its pending operation becomes `WAKE obj`, and it waits for its turn like at any other scheduling point. When it is picked, the model gives it the monitor back with the old count, and the hook enters the real monitor that many times. Nobody else can hold the real monitor at that point, so the enters never block. If the real monitor is still held after the exits, the thread entered it in code the rewriter didn't see, which is a tool error.
This is simpler than the real `Wait` plus waking threads with `lock (obj) { PulseAll }`: the controller never has to take a lock the program uses, so there is no lock order between the two to get wrong.

**Pulse.** `Hooks.MonitorPulse(obj)` checks that the monitor is held. It then moves one thread from the model's wait queue to "pulsed". When several threads are waiting, the choice of which one is a decision: the strategy makes it and the log records it. `PulseAll` moves every waiting thread. Neither one is a scheduling point. The real `Pulse` isn't called, because no thread is inside a real `Monitor.Wait`.

**Join.** `JOIN t` is enabled once `t` has ended. The hook then calls the real `t.Join()`, which returns right away, since `t` only has the end of the wrapper left to run.

**Abort.** A run can end early because of a failure, a deadlock, the step limit or the watchdog. The controller then sets the run's abort flag and wakes every paused thread with `PulseAll`. Each one throws `RunAbortedException` from its hook and unwinds, and the `finally` blocks of its `lock` statements still run. A thread aborted at `WAKE` doesn't take its monitor back, so `Hooks.MonitorExit` skips the real exit while aborting when the thread doesn't hold the monitor. Events after the abort aren't logged: the threads now unwind at the same time, in no fixed order. The next run doesn't start until every managed thread has ended. If one doesn't end within the watchdog time, the run ends as a tool error naming the thread. .NET can't stop or inspect another thread, so a stuck thread is left behind. Every managed thread is a background thread, so it can't keep the process alive, and its hooks pass straight through once its run is over, so it can't disturb the next run.

**Watchdog.** A granted thread has 10 seconds (configurable) to pause or end. If it doesn't, the run stops with a tool error naming the thread and the last event it logged. (.NET has no way to get another thread's stack trace.) This catches code that blocks on something Milestone 1 doesn't see (a wait handle, I/O, a framework lock held around a callback into user code) and loops that never reach a scheduling point.

Only one run is active per process at a time: `Scheduler.Run` serializes them. The test project turns off xUnit's parallel execution, because a test calling hooks outside a run while another test's run is active would look like an unmanaged thread to that run.

T0 pauses at `BEGIN` like every other thread, so every log starts with `1  T0  BEGIN  of 1`.

## 3. Run outcomes

| Outcome | Meaning |
|---|---|
| `PASS` | every managed thread ended normally |
| `FAIL_EXCEPTION` | some thread threw, e.g. a failed `Check.That(...)` in `Run()` |
| `FAIL_DEADLOCK` | threads remain, but none can go ahead. The report lists each one's pending operation and which thread owns the monitor it wants. |
| `FAIL_STEP_LIMIT` | the run passed `MaxSteps` events (default 100,000) |
| `TOOL_ERROR` | the tool lost control (watchdog, unmanaged thread, replay divergence). This isn't a bug in the program. |

`Explore` stops at the first `FAIL_*` or `TOOL_ERROR`. Tool errors are reported apart from bugs.

## 4. Picking the next thread

```csharp
interface IStrategy
{
    ManagedThread PickThread(IReadOnlyList<ManagedThread> enabled);  // sorted by thread id
    ManagedThread PickWaiter(IReadOnlyList<ManagedThread> waiters);  // in the order they started waiting
    void Recorded(LogEvent e) { }  // every event, right after it is logged; replay checks it here
}
```

The rules for when a thread is enabled, and what each operation does to the model, live in `SchedulerModel`. It has no real threads in it, so the rules are tested on their own, and the runtime only calls it while it holds the turn.

`RandomStrategy` holds one `new Random(runSeed)` and returns `list[random.Next(list.Count)]`. When the list has one entry it doesn't draw.

Seeds: `Finder.Explore(factory, options)` creates `var master = new Random(seed)`, and run `k` uses `runSeed = master.Next()`. A failure reports the seed, `k` and `runSeed`.

Determinism rules for the scheduler code:

- A decision depends only on a sorted list and `Random`.
- The scheduler never iterates over a `Dictionary` or `HashSet` to decide anything. Reference-equality dictionaries are used only for lookups.
- Threads are identified by start order (`T0`, `T1`, ...) and objects by first use in the run (`@0`, `@1`, ...). Never by `RuntimeHelpers.GetHashCode`, `ManagedThreadId` or thread names.
- The .NET docs don't promise that a seeded `System.Random` gives the same numbers across major .NET versions. `global.json` pins the SDK, so every machine runs the same version. Replay reads the log rather than the seed, so a saved log replays on any version. If seed stability across versions is ever needed, a fixed algorithm can replace `Random` behind `IStrategy` without changing anything else.

## 5. Run log

Each run builds its log in memory. Failing runs are written to `race-finder-logs/<Program>-seed<seed>-run<k>.log` under the test output folder. An option writes every run, for debugging.

The format is plain UTF-8 text with one event per line, so it is easy to read, diff, and parse without a JSON library. Columns are separated by tabs (aligned here so it reads well):

```
race-finder-log 1
program   RaceFinder.Programs.Buggy.LostUpdate
seed      42
run       3
run-seed  1559595546
outcome   FAIL_EXCEPTION T0 RaceFinder.CheckFailedException at LostUpdate.Run:29
message   count is 1, expected 2

#   thread  event   target               site                     choice
1   T0      START   T1                   LostUpdate.Run:24        of 1
2   T0      START   T2                   LostUpdate.Run:25        of 2
3   T1      BEGIN                                                 of 2
4   T2      BEGIN                                                 of 2
5   T1      VREAD   LostUpdate._count @0 LostUpdate.Increment:17  of 2
6   T2      VREAD   LostUpdate._count @0 LostUpdate.Increment:17  of 2
7   T2      VWRITE  LostUpdate._count @0 LostUpdate.Increment:17  of 2
8   T2      END
9   T1      VWRITE  LostUpdate._count @0 LostUpdate.Increment:17  of 1
10  T1      END
11  T0      JOIN    T1                   LostUpdate.Run:26        of 1
12  T0      JOIN    T2                   LostUpdate.Run:27        of 1
```

- **event**: `BEGIN`, `END`, `START`, `JOIN`, `MENTER`, `MTRY`, `MEXIT`, `WAIT`, `WAKE`, `PULSE`, `PULSEALL`, `VREAD`, `VWRITE`, `ATOMIC`.
- **target**: a thread id, an object id (`@n`), or a field plus an object id. Static fields, and fields reached through `Volatile` or `Interlocked`, have no object id.
- **site**: type, method and line. The file stores the full type name; it is shortened above.
- **choice**: `of N` on a scheduling point (the thread was picked from N enabled threads). After it can come `busy` (a `TryEnter` that returned false) or `timeout` (a `WAKE` or `JOIN` that timed out). A pulse with several waiters shows `wakes T3`. Empty otherwise.

Non-decision events (`MEXIT`, `WAIT`, `PULSE`, `END`) are logged as well. Replay uses them to catch a divergence at the exact line, and the viewer in a later milestone can draw them.

## 6. Replay

`Finder.Replay(factory, log)` (or a log file path) runs the program once with a `ReplayStrategy`:

- At each scheduling point it takes the next logged point event and picks that thread. If that thread isn't enabled, replay stops.
- For a pulse with several waiters, it picks the logged waiter.
- Each event the run produces, decision or not, is checked against the next logged line: same thread, event, target and site. The first mismatch stops the run with `TOOL_ERROR: replay diverged at event #n`, showing the expected and actual lines. This also catches a program that varies for reasons other than thread order, such as string hash codes (randomized per process in .NET), the clock or unseeded randomness. Without the check it would quietly replay something else.
- When the run ends, its outcome must match the logged one: kind, thread, exception type, and the site where the exception was thrown (the top stack frame in rewritten code). The message is shown but not compared.

The entry class is `Finder`, not `RaceFinder`: a class with the same name as its namespace makes every `RaceFinder.X` reference ambiguous. Replay also checks that the log is for the same program type. A run counts as reproduced only when every event matched and the outcome is the same; otherwise the result is `TOOL_ERROR` saying what differed.

Replay needs only the file (`LogReader`), so a log written in CI or on another machine replays locally. A run can also be repeated from its `run-seed` with `RandomStrategy`, but the log is the main way.

## 7. Test programs and tests

```csharp
public interface IConcurrentProgram
{
    /// Runs on managed thread T0. Start threads, join them, check the result; throw to report a failure.
    void Run();
}
```

`Check.That(condition, message)` throws `CheckFailedException`. Each run gets a new instance, made on `T0` from a factory such as `() => new LostUpdate()`. Programs keep their state in instance fields, not static ones, so one run can't leak into the next.

Buggy programs:

| Program | Planted bug | Expected |
|---|---|---|
| `LostUpdate` | two threads run `_count++` on a `volatile int` | `FAIL_EXCEPTION` (count is 1) |
| `CheckThenAct` | booking calls `Available()` and `Book()` as two separate `lock` blocks; two threads both take the last seat | `FAIL_EXCEPTION` (seats < 0) |
| `LockOrderDeadlock` | T1 locks A then B; T2 locks B then A | `FAIL_DEADLOCK` |
| `PulseWrongThread` | one-slot buffer with 2 producers and 2 consumers. It uses `while` loops but `Monitor.Pulse`, so a consumer can wake the other consumer instead of the waiting producer, and everyone ends up waiting. | `FAIL_DEADLOCK` |
| `PublishBeforeInit` | the writer sets `volatile` `_ready = true` before `_value = 42`; the reader sees `_ready` but `_value == 0` | `FAIL_EXCEPTION` |

Correct programs:

| Program | What it checks |
|---|---|
| `InterlockedCounter` | two threads run `Interlocked.Increment(ref _count)`; always 2 |
| `AtomicBooking` | check and book in one `lock`; the booking calls a helper that takes the same lock again (reentrancy); `Available()` is `[MethodImpl(Synchronized)]` |
| `OrderedLocks` | both threads lock A then B |
| `BoundedBuffer` | the same buffer as `PulseWrongThread`, with `PulseAll` |
| `SafePublication` | `_value = 42` then `_ready = true`; main joins the worker |

Unit tests (no rewriting needed):

- `RunLogTests`: writing then reading a log gives the same log; a bad header or version is rejected.
- `RandomStrategyTests`: the same seed gives the same picks, and every pick comes from the list.
- `SchedulerModelTests`: reentrant enter/exit counts; wait releases the count and restores it; pulse moves one waiter and pulse-all moves all of them; the enabled rules.
- `ReplayStrategyTests`: picks the logged thread; reports a divergence when the logged thread isn't enabled.

Tests that run the programs (they use the rewritten `RaceFinder.Programs.dll`):

- `BuggyProgramTests`: seed 42, at most 10,000 runs per program; each one finds a failure of the expected kind.
- `CorrectProgramTests`: seed 42, 10,000 runs per program; no failure and no tool error.
- `ReplayTests`: replays each found failure 50 times from the written file. Every replay gives the same outcome, exception site and event lines.
- `DeterminismTests`: explores twice with seed 42 and gets the same run index and the same log text both times. It also compares each log with `Golden/<Program>.log`, ignoring line-ending differences. CI runs on Linux and Windows, so matching golden files there show that a seed gives the same result on different machines. Setting `RACEFINDER_UPDATE_GOLDEN=1` rewrites the golden files when a program is changed on purpose.
- `RewriteTests`: the rewriting keeps behavior. A `lock` body that throws still releases the monitor, reentrancy works, `Wait`/`Pulse` without the lock throw `SynchronizationLockException`, a `[MethodImpl(Synchronized)]` method behaves the same, rewriting twice changes nothing, and an exception on a worker thread is reported as a failure instead of crashing the test process.

CI (`.github/workflows/ci.yml`): runs on push and pull request, on `ubuntu-latest` and `windows-latest`, with `actions/setup-dotnet` reading `global.json`, using `dotnet test`. The tests normally delete their log folders; CI sets `RACEFINDER_LOG_DIR` so they are kept, and when a job fails the `race-finder-logs` folder is uploaded as an artifact.

## 8. Known limits in Milestone 1

- Races on plain fields alone aren't found (see section 1).
- Only threads made with `new Thread(...)` in rewritten code and started with `Start()` are managed. If thread pool threads, tasks, `async` continuations, `Parallel` or timers run rewritten code during a run, that's a tool error.
- No `System.Threading.Lock`, `SemaphoreSlim` or other primitives yet, and no `Thread.Interrupt`. `Thread.Sleep` really sleeps, which only slows the run down.
- Code that blocks where the rewriter can't see it gets stopped by the watchdog and reported as a tool error.
- Code inside a static constructor runs without control.
- .NET has no exception type that `catch (Exception)` skips. So code that catches every exception and keeps looping can hold off an abort, and the watchdog then reports it.
- Methods that had `[MethodImpl(Synchronized)]` no longer show it through reflection.
- A program must not depend on hash codes, the clock or unseeded randomness. Replay reports such a program as diverged.

## 9. Order of work

Each step is one commit, and each leaves `dotnet test` passing.

1. Solution skeleton: `global.json`, the four projects, xUnit, the MSBuild rewrite step (the rewriter copies the DLL unchanged for now), one smoke test.
2. Run log: `LogEvent`, `RunLog`, `LogWriter`, `LogReader`, tests.
3. Model and strategies: `ManagedThread`, `MonitorState`, `SchedulerModel` with the enabled rules, `RandomStrategy`, `ReplayStrategy`, tests.
4. Runtime: `Hooks`, the thread wrapper, the controller loop, handoff, abort, watchdog.
5. Rewriter: `Monitor` enter/exit/try-enter, synchronized methods, `Wait`/`Pulse`, sites from the PDB.
6. Rewriter: thread creation, start and join; `volatile`, `Volatile.*`, `Interlocked`; static constructors.
7. `Finder.Explore` and `Finder.Replay`, and writing log files.
8. The 10 programs, the tests that run them, the golden logs.
9. CI workflow; tick the Milestone 1 boxes in the README.

## Done when

- Every buggy program fails with the expected outcome within 10,000 runs at seed 42.
- No correct program fails or hits a tool error in 10,000 runs.
- Every failure replays 50 times to the same outcome, exception site and event lines.
- The golden logs match on both Linux and Windows in CI.
