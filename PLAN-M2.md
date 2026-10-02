# Milestone 2 plan: smarter search

This is the design for Milestone 2. It builds on the Milestone 1 design in [PLAN.md](PLAN.md) and changes it only where this file says so. It covers:

- PCT search, with bug depth as a setting
- `System.Threading.Lock`, `SemaphoreSlim`, `ReaderWriterLockSlim` and `ManualResetEventSlim`
- virtual time for `Thread.Sleep`, timed waits, `System.Threading.Timer` and the clocks programs read
- deadlock reports that name the lock cycle
- a second set of test programs

Tasks, `async`/`await` and the thread pool stay in Milestone 3, designed in [PLAN-M3.md](PLAN-M3.md). The viewer and shrinking stay in Milestone 4.

## 1. New primitives

The approach is the same as for monitors. The real primitive still runs, inside the hook. The scheduler keeps its own model of each object's state and grants an operation only when the model says it won't block, so the real call returns at once. The model is updated after the real call returns. If the real call throws (`LockRecursionException`, `SemaphoreFullException`, `ObjectDisposedException`), the model stays as it was and the exception reaches the program as usual.

A model object is created on first use. It reads the real object's current state (`CurrentCount` for a semaphore, `IsSet` for an event), so constructors need no hook: until its first hooked call, nothing has touched the object.

| Type | Hooked members | Event kinds | Enabled when |
|---|---|---|---|
| `Lock` | `Enter`, `EnterScope`, `TryEnter` (3 overloads), `Exit`, `Scope.Dispose` | `LENTER`, `LTRY`, `LEXIT` | as for a monitor: free, or owned by this thread |
| `SemaphoreSlim` | `Wait()`, `Wait(int)`, `Wait(TimeSpan)`, `Release()`, `Release(int)` | `SWAIT`, `SRELEASE` | count > 0 |
| `ReaderWriterLockSlim` | `Enter`/`TryEnter`/`Exit` for read, upgradeable read and write | `RENTER`, `UENTER`, `WENTER`, `REXIT`, `UEXIT`, `WEXIT` | read: no writer. Upgradeable: no writer and no other upgradeable holder. Write: no writer, and no reader other than this thread's upgradeable hold |
| `ManualResetEventSlim` | `Wait()`, `Wait(int)`, `Wait(TimeSpan)`, `Set`, `Reset` | `EWAIT`, `ESET`, `ERESET` | the event is set |

- **`Lock`.** `lock (x)` on a `Lock` compiles to `var s = x.EnterScope(); try { ... } finally { s.Dispose(); }`. The `Dispose` hook takes `ref Lock.Scope`. It finds the lock through the scope's private `_lockObj` field, read with `[UnsafeAccessor]`, which is fast and needs no reflection at run time. If a future .NET renames the field, the accessor throws `MissingFieldException` on first use, and the runtime turns that into a tool error naming the field.
- **`ReaderWriterLockSlim`.** The model doesn't need to know the lock's recursion policy. A thread that already holds a mode may always try to enter again, and so may a thread that reads and asks to write. Under `NoRecursion`, which is the default, the real call then throws `LockRecursionException`, the same as without the tool, and the model stays as it was. Like the real lock, a writer that is blocked holds back new readers and upgradeable readers; a writer that could go in right away holds back nobody, since it hasn't reached the real lock yet.
- **`SemaphoreSlim` and the deadlock report.** A semaphore has no owner. For the report, the model counts the permits each thread has taken and not given back, and treats those threads as holders. That's exact when the semaphore is used as a mutex, which is the case that deadlocks, and only a hint otherwise.
- **Non-decision events.** `LEXIT`, `SRELEASE`, the `*EXIT` events, `ESET` and `ERESET` aren't scheduling points, like `MEXIT`. A release of more than one permit is logged with its count in the target, as in `@2 +3`.

**Members the tool can't control.** Some members of these types aren't modeled: `WaitAsync`, the overloads that take a `CancellationToken`, and `WaitHandle`/`AvailableWaitHandle`. Blocking calls on primitives Milestone 2 doesn't model are in the same group: `WaitHandle.WaitOne/WaitAll/WaitAny`, `Mutex`, `Semaphore`, `AutoResetEvent`, `ManualResetEvent`, `Barrier`, `CountdownEvent`, `SpinLock`. In front of each such call, the rewriter puts `Hooks.Unsupported("member", site)` and leaves the call itself unchanged. Inside a run, that hook records a tool error naming the member and the site; outside a run it does nothing. Milestone 1 would only have caught these through the watchdog, ten seconds later, with a stack trace. Property getters such as `CurrentCount`, `IsSet` and `IsReadLockHeld`, and `Dispose`, run unchanged.

## 2. Virtual time

Each run has a virtual clock that starts at 0 ms and moves only when the scheduler moves it. Hooked code never really sleeps or waits on a timeout, so a program that sleeps for a minute runs in a few milliseconds.

**Deadlines.** Any operation with a finite timeout gets a deadline: `now + timeout` at the moment of the call. That covers `Thread.Sleep`, `Monitor.Wait(timeout)`, timed `Join`, timed `TryEnter`, timed semaphore and event waits, and the next firing of a timer. An infinite timeout has no deadline.

**The rule.** An operation can go ahead in one of two ways:

- normally, when its resource allows it (the monitor is free, the event is set, and so on). The clock doesn't move.
- by timing out, when its deadline is the earliest of all pending deadlines (ties included). Picking it moves the clock to that deadline, if the clock isn't there already.

**Waits that can't finish timing out.** A `Monitor.Wait` that times out has to take the monitor back before it returns. While another thread holds the monitor, such a wait can't time out, and it doesn't count when the earliest deadline is worked out. Without that, a holder that sleeps for longer than the wait's timeout would hold back every deadline and look like a deadlock. Once the monitor is free, the wait times out at once if its deadline has passed. The clock never goes back.

**Timed `TryEnter`.** `Monitor.TryEnter(obj)` and `TryEnter(obj, 0)` have a deadline of now, so they behave as in Milestone 1: always enabled, and busy if the monitor is owned. With a longer timeout, `TryEnter` waits for the monitor until its deadline is the earliest.

**Change from Milestone 1.** In Milestone 1, a timed operation could time out at any step. Now deadlines fire in order: a 100 ms wait can't time out before a 50 ms sleep ends. A timeout can still fire while other threads have work to do, as it can on a busy machine. It's still a choice the strategy makes, so races between a timeout and real work are still explored. The Milestone 1 programs have no timed operations except `Join(0)` and `TryEnter(0)`, whose deadline is now. Their golden logs keep the same events; only the header changes (section 5).

**`Thread.Sleep` and `Thread.Yield`.** `SLEEP` is an operation that can only time out. `Sleep(0)` and `Thread.Yield()` are a `SLEEP` with a deadline of now: a plain scheduling point. `Sleep(Timeout.Infinite)` never times out. A thread in it counts as blocked, and the deadlock report says "sleeps forever".

**Clocks.** The rewriter routes the following through the virtual clock during a run: `DateTime.UtcNow`, `DateTime.Now`, `DateTimeOffset.UtcNow`, `DateTimeOffset.Now`, `Environment.TickCount`, `Environment.TickCount64`, `Stopwatch.GetTimestamp()` and the `Stopwatch` instance members. For `Stopwatch` instances, the hooks keep the start time and the elapsed time in a `ConditionalWeakTable`. The clock reads 2026-01-01T00:00:00Z plus virtual time, and local time uses a fixed offset of 0, so a run gives the same values on every machine. Reading a clock isn't a scheduling point and isn't logged. Its value depends only on the schedule, so replay gets the same value too. Outside a run, every clock hook returns the real time.

**Timers.** `new Timer(callback, state, due, period)` in rewritten code is a `START` that makes a managed timer thread, named by start order like any other thread. In a run, the real `Timer` the program gets back never fires; it only stands for the timer in `Change` and `Dispose`. The timer thread runs in a loop:

1. `SLEEP @n` until the due time. The timer is armed when it is made, so this is the thread's first pause, in place of `BEGIN`.
2. run the callback
3. if the callback changed the timer, wait for that due time; else, if there is a period, `SLEEP` for it and repeat; else wait until `Change` arms the timer again

`Dispose` lets the waiting thread go ahead without firing, and it ends. A thread waiting on a stopped timer can't time out, so a run where everyone else waits for it is a deadlock, and the report says the timer is not due. `using` on a timer compiles to `IDisposable.Dispose`, so that call goes through a hook too, which disposes anything but a timer as before.

`Change` and `Dispose` update the timer's deadline, which is logged as the non-decision events `TCHANGE` and `TSTOP`. Timer threads don't keep a run alive: once every other thread has ended, the run ends, and pending firings are dropped. As a result, a periodic timer no longer runs forever. Two limits come with this:

- A real `Timer` can run its callback again while the previous call is still running. Here it can't, because one timer has one thread.
- Overloads that take a `TimerCallback` with `Timeout.Infinite` work, and `System.Timers.Timer` isn't supported (`Hooks.Unsupported`).
- A timer thread paused inside its callback when the other threads end is stopped there, like a background thread when a process exits.

## 3. Deadlock reports with the lock cycle

When no thread can go ahead, the scheduler builds a wait-for graph. There is an edge from each blocked thread to each thread that holds what it waits for:

| Blocked on | Edges to |
|---|---|
| monitor, `Lock`, or a write lock that's taken | the owner |
| a read or upgradeable lock that a writer holds | the writer |
| a write lock that readers hold | each reader |
| `SemaphoreSlim` at 0 | each thread that holds a permit (section 1) |
| `Join(t)` | `t` |
| an event that's not set, a wait that was never pulsed, `Sleep(Infinite)` | none |

The report starts with the shortest cycle, found with a search from each thread in id order. That makes it deterministic and readable. Threads in the cycle come first, then every other blocked thread:

```
lock cycle: T1 -> T2 -> T1
  T1 holds @0 (since LockOrderDeadlock.Transfer:24) and wants @1 at LockOrderDeadlock.Transfer:26
  T2 holds @1 (since LockOrderDeadlock.Transfer:24) and wants @0 at LockOrderDeadlock.Transfer:26
also blocked:
  T0 joins T1, which has not ended at LockOrderDeadlock.Run:17
```

When there is no cycle, the first line is `no lock cycle`, followed by one line per thread, as in Milestone 1. That happens when everyone waits on an event that nobody can set, or on a pulse that never comes. A join in the cycle holds nothing, so the next thread's line says only what it wants, for example `T2 wants @0 at B:1` after `T1 holds @0 (since A:1) and joins T2 at A:2`.

The report goes into the outcome's message, which replay shows but doesn't compare. It is also on `RunReport.Deadlock` and `RunResult.Deadlock`, as a `DeadlockReport`: the cycle's links (thread, what it holds, since where, what it wants, where), and every blocked thread with the threads it waits for. Each resource remembers where each holder took it, for the "since" sites. The golden logs of the two deadlocking Milestone 1 programs change only in their message line.

## 4. PCT search

PCT ("probabilistic concurrency testing", Burckhardt et al., ASPLOS 2010) finds a bug of depth `d` in a run of `k` steps with `n` threads with probability at least `1 / (n · k^(d-1))` per run. Depth means how many ordering constraints have to line up. Random walks do much worse on bugs that need one exact order deep into a long run.

`PctStrategy(runSeed, depth, k)`:

- **Priorities.** Each thread gets a priority the first time it shows up in an enabled list. It is inserted at a random place among the existing priorities, so the order is a random permutation. The draws happen in the order threads first appear, which the schedule fixes.
- **Change points.** Before the run, `d - 1` change points are drawn: distinct step numbers from 1 to `k`. A step is a call to `PickThread`.
- **Pick.** At each step, the strategy picks the enabled thread with the highest priority. When step `i` is change point number `j`, the thread it just picked drops to priority `j`, below every starting priority, after this step.
- **Waiters.** `PickWaiter`, the choice of thread for a pulse, picks the highest priority too.
- **Fairness.** PCT can starve a thread forever: a high-priority thread that spins on `Thread.Yield` waiting for a low-priority one never stops being picked. After `10 · k` steps, the rest of the run uses random picks, from the same `Random`. A spin loop then doesn't run all the way to `MaxSteps`.

**Settings** (`ExploreOptions`):

- `Search = SearchKind.Random | SearchKind.Pct`. The default stays `Random`, so every Milestone 1 result and golden log stays as it is. The new programs that need PCT ask for it.
- `BugDepth`, default 3.
- `k` isn't a setting. Run 0 is a random run that measures the program. After each run, `k = max(k, steps in that run)`, where the steps are the logged decisions (`Finder.Steps`). That depends only on the seed and the program, so exploration stays deterministic.

The run log records which search made it (section 5), so a run can be repeated from its run seed: `Finder.Strategy(log.Search, log.RunSeed)` gives the strategy that made it. Replay still uses only the logged events.

## 5. Log format, version 2

Version 2 adds the following to the format:

- **Header:** a `search` line after `run-seed`: `random`, or `pct depth 3 k 57`.
- **Events:** `LENTER`, `LTRY`, `LEXIT`, `SWAIT`, `SRELEASE`, `RENTER`, `UENTER`, `WENTER`, `REXIT`, `UEXIT`, `WEXIT`, `EWAIT`, `ESET`, `ERESET`, `SLEEP`, `TCHANGE`, `TSTOP`.
- **Choice:** a `clock <ms>` token, added when a pick moves the clock, as in `of 2 timeout clock 150`. Replay checks it like any other part of the line.
- **Targets:** a sleep's target is its length (`150ms`, `0ms`, `infinite`), and a multi-permit release adds `+n`.

`LogReader` reads versions 1 and 2, and `LogWriter` writes version 2. The Milestone 1 golden logs are written again: the header gets the `search random` line, and the events stay the same. That last part is checked: the old and new files are compared line by line, apart from the header.

## 6. Rewriter

The mappings get new entries in `HookSet`, all built the same way as the `Monitor` ones (prefix plus parameters plus site):

- `System.Threading.Lock` → `Lock*`, plus `Lock+Scope::Dispose` → `LockScopeDispose(ref Scope, site)`
- `SemaphoreSlim` → `Semaphore*`, `ReaderWriterLockSlim` → `RwLock*`, `ManualResetEventSlim` → `Event*`
- `Thread::Sleep`, `Thread::Yield` → `ThreadSleep`, `ThreadYield`
- the clocks → `Clock*` (`ClockUtcNow`, `ClockTickCount64`, `ClockTimestamp`, ...), and the `Stopwatch` members → `Stopwatch*`. Their hooks have other names than the members, so `HookSet` maps them one by one
- the clock members listed in section 2, mapped to `Clock*`
- `System.Threading.Timer` constructors, `Change` and `Dispose` → `Timer*`
- a list of unsupported members that get `Hooks.Unsupported` in front of them (section 1)

A call through an instance method on a struct (`Lock.Scope`) passes the address, so the hook takes a `ref` parameter. `HookSet` learns to match `T&` against `ref T`.

## 7. Test programs

There are eight new pairs. Each correct program is the fixed version of the buggy one in its row.

| Buggy | Bug | Expected | Correct |
|---|---|---|---|
| `LockScopeDeadlock` | lock order inversion with `System.Threading.Lock` | `FAIL_DEADLOCK`, cycle T1→T2→T1 | `LockScopeOrdered` |
| `MixedDeadlock` | T1 holds a `lock` and waits on a `SemaphoreSlim(1)`, T2 holds the permit and wants the lock | `FAIL_DEADLOCK`, cycle across both kinds | `MixedOrdered` |
| `SemaphoreLeak` | an early return skips `Release`, so later workers wait forever | `FAIL_DEADLOCK`, `no lock cycle` | `SemaphoreFinally` |
| `ReadThenWrite` | a cache reader drops its read lock and takes the write lock without checking again, so the value is built twice | `FAIL_EXCEPTION` | `UpgradeableCache` |
| `LostSignal` | `Reset` after `Set` can wipe a signal before the waiter sees it | `FAIL_DEADLOCK`, `no lock cycle` | `CountedSignal` (semaphore) |
| `SleepToStart` | main sleeps 100 ms to "let the worker start", then reads its result | `FAIL_EXCEPTION` | `JoinToStart` |
| `TimerRace` | a timer callback and main both do `_count++` on a volatile field | `FAIL_EXCEPTION` | `TimerLocked` |
| `DeepOrder` | three threads with 30 steps each; it fails only if T2 runs one write between two writes of T1, and T3 has run before both | `FAIL_EXCEPTION` | `DeepOrderLocked` |

**Tests:**

- **Buggy, correct, replay and determinism.** The Milestone 1 tests are generalized over both program sets. Buggy programs must fail within 10,000 runs at seed 42, and correct ones must pass 10,000 runs. Each failure replays 50 times, and each buggy program has a golden log. Every program runs under both `Random` and `Pct`, except `DeepOrder`, which uses `Pct` only.
- **`PctSearchTests`** (with `PctStrategyTests` for the strategy on its own).
  - `DeepOrder` is found by PCT (depth 3) within 10,000 runs, and not found by random walk in 10,000 runs. Both results are deterministic for seed 42, so this is a stable test, not a flaky benchmark. If the random walk ever finds it, the program gets deeper.
  - PCT priorities are a permutation, change points are distinct, and the same seed gives the same picks.
  - The fairness fallback ends a spin-wait program.
- **`VirtualTimeTests`.**
  - Deadlines fire in order.
  - `Sleep(60_000)` finishes in under a second of real time.
  - Clocks read the same in a run and in its replay.
  - A periodic timer doesn't keep a run alive.
  - `Sleep(Infinite)` is reported as a deadlock.
- **`DeadlockReportTests`.** Cycles through monitors, `Lock`, write locks, semaphores and joins; no-cycle reports; the order of "also blocked".
- **`RewriteTests`.** A `Lock` scope releases on an exception. Recursion under `NoRecursion` still throws `LockRecursionException`, and an over-release still throws `SemaphoreFullException`. `WaitAsync` and `AutoResetEvent` give a tool error naming the member. Outside a run, everything behaves as without the tool.

**Run time.** The suite takes about 75 s now. Doubling the program count and running both searches would make that about 5 minutes. To avoid that, the correct programs get 10,000 runs under `Random` and 2,000 under `Pct`. The milestone's promise is about bugs found within 10,000 runs; the correct programs only have to show that nothing is reported. As built, the suite takes about 4 minutes on a laptop. Most of that is the correct programs' 10,000 random runs each, and the 10,000 random runs that show `DeepOrder` stays hidden from a random walk.

## 8. Limits in Milestone 2

- Tasks, `async`/`await`, the thread pool, `Parallel` and `System.Timers.Timer`: these come in Milestone 3, and until then are tool errors (`Hooks.Unsupported`) rather than watchdog timeouts.
- `CancellationToken` overloads, `WaitAsync`, kernel wait handles, `Barrier`, `CountdownEvent` and `SpinLock`: also tool errors.
- A timer's callback doesn't overlap with itself.
- String hash codes are still randomized per process. A program that depends on them is reported as diverged on replay. This is the last "hard case" in the README that Milestone 2 doesn't cover.
- Races on plain fields still can't be found, as in Milestone 1.

## 9. Order of work

Each step is several commits, each of which builds, and `dotnet test` passes at the end of each step.

1. Log format version 2: the new event kinds, `clock`, the `search` header, reading versions 1 and 2, and the golden logs written again.
2. Model: `Lock`, semaphore, reader/writer lock and event state, and their enabled rules, with tests.
3. Virtual clock in the model: deadlines, the earliest-deadline rule, `SLEEP`, and the new timed semantics, with tests.
4. Wait-for graph and the cycle report, with tests.
5. Runtime hooks and rewriter mappings for the new primitives, sleeps, clocks and `Hooks.Unsupported`, plus the `ref` parameter matching.
6. Timers: timer threads and the rule that they don't keep a run alive.
7. `PctStrategy`, and `Search` and `BugDepth` in `ExploreOptions`.
8. The 16 new programs and their tests, the golden logs, and the `DeepOrder` comparison.
9. Tick the Milestone 2 boxes in the README, and update its status.

## Done when

- Every Milestone 1 and Milestone 2 buggy program fails as expected within 10,000 runs at seed 42.
- No correct program fails or hits a tool error.
- PCT finds `DeepOrder` and random walk doesn't, in 10,000 runs each.
- Every deadlock report names the cycle, when there is one.
- A sleep or timeout of any length takes no real time.
- Every failure replays 50 times, and the golden logs match on Linux and Windows in CI.
