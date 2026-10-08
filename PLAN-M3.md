# Milestone 3 plan: tasks and async

This is the design for Milestone 3. It builds on [PLAN.md](PLAN.md) and [PLAN-M2.md](PLAN-M2.md) and changes them only where this file says so. It covers:

- `Task.Run`, `Task.Factory.StartNew`, `ContinueWith` and the thread pool's `QueueUserWorkItem`
- `await` continuations, including `ConfigureAwait(false)` and `Task.Yield`
- blocking on tasks: `Wait`, `Result`, `GetAwaiter().GetResult()`, `WaitAll`, `WaitAny`
- `Task.Delay`, `CancelAfter` and timed `CancellationTokenSource`s on virtual time
- `SemaphoreSlim.WaitAsync`, the usual async lock
- a controlled UI thread with its own `SynchronizationContext`, for UI-thread code
- programs whose entry point is `async Task RunAsync()`
- a third set of test programs

`Parallel`, `Channel<T>`, `ValueTask`s backed by an `IValueTaskSource`, the viewer and shrinking stay out (sections 9 and 10).

## 1. The idea: one task scheduler per run

In .NET, every place where async code can switch threads goes through two points: a `TaskScheduler`, which runs queued tasks, and a `SynchronizationContext`, which runs posted callbacks. `Task.Run`, `ContinueWith`, `Task.Factory.StartNew`, `Task.Yield` and the continuation of an `await` all end up in one of them. Milestone 3 owns both points for the length of a run. The async machinery itself (the state machines the compiler writes, `AsyncTaskMethodBuilder`, `TaskCompletionSource`, `WhenAll`) stays as it is and isn't rewritten.

Each run gets a `RunTaskScheduler`:

- **Queuing.** `QueueTask(task)` starts a new managed thread whose body is `TryExecuteTask(task)`. The thread gets the next id, like any thread, so a task is named by the thread that runs it: `T5 (task @3)`. Queuing is logged as the non-decision event `QUEUE`, with the new thread and the task as its target. It isn't a scheduling point, because the framework often queues from inside a task completion, where pausing is unsafe. The new thread pauses at `BEGIN` right away, so when the task's body starts is still a scheduling decision.
- **Inlining.** The framework asks `TryExecuteTaskInline` whether a continuation may run on the thread that just finished the task it waited for. It asks only when inlining is allowed: never for a `TaskCompletionSource` made with `RunContinuationsAsynchronously`, for example. On the real thread pool, the answer depends on the stack depth and on luck, and both answers happen in production. So here the answer is a decision, made by the strategy and logged on a `CONT` event as `inline` or `queue`. That's how the "continuation runs inline while the caller still holds a lock" class of deadlocks gets found (program `InlineContinuationDeadlock`). A task that was already queued is never inlined, since its own thread will run it.
- **Every managed thread is inside the run's scheduler.** The body of every managed thread (`T0`, threads made with `new Thread`, timer threads, task threads) runs as a task on the run's scheduler, executed in place on that thread. So `TaskScheduler.Current` is the run's scheduler everywhere in the run. That one change routes `Task.Factory.StartNew`, `ContinueWith`, `new Task(...).Start()`, `Task.Yield` and every `await` without a `SynchronizationContext` through the run's scheduler, with no hook. An exception that escapes a thread body ends up in that task; the runtime takes it out and reports it exactly as before.

Only three ways around the run's scheduler remain in user code, and the rewriter closes them:

- `Task.Run` and `ThreadPool.QueueUserWorkItem` use the real pool on purpose. Hooks send them to the run's scheduler.
- Code that names `TaskScheduler.Default` gets the run's scheduler from a hook on its getter.
- `ConfigureAwait(false)` asks for the default scheduler. In a run, the hook turns it into `ConfigureAwait(true)`. The continuation then goes to the run's scheduler, and the inline-or-queue decision above covers both things `false` allows on the real pool: running inline on the completing thread, or running later on another thread.

Visible differences in a run, all listed in section 10: `TaskScheduler.Current` is never `Default`, `Task.CurrentId` always has a value, and `Thread.CurrentThread.IsThreadPoolThread` is false on task threads.

**Framework code that queues to the pool on its own** (for example `Channel<T>`, or `Task.WaitAsync(TimeSpan)`) can still run a continuation from rewritten code on a real pool thread. Milestone 1 already reports rewritten code on a thread the run doesn't manage as a tool error. That message now says it ran on a thread pool thread, and that the likely cause is framework code queuing a continuation itself, naming the site.

## 2. Waiting for tasks

| Call | Event | Enabled when |
|---|---|---|
| `task.Wait()`, `Wait(int)`, `Wait(TimeSpan)` | `TWAIT @n` | the task is complete; a timed wait can also time out on the virtual clock |
| `task.Result`, `GetAwaiter().GetResult()` and the configured awaiters' `GetResult()` | `TWAIT @n` | the task is complete |
| `Task.WaitAll(...)` | `TWAITALL @a @b ...` | all are complete (timed overloads as above) |
| `Task.WaitAny(...)` | `TWAITANY @a @b ...` | any is complete; the result is the index of the first complete one in the list |

A hook pauses only if the task isn't complete yet. Otherwise the call goes straight through, which is what happens when the compiler's `await` calls `GetResult()` on a task it knows is complete. Whether a task is complete is read from the real task (`IsCompleted`) when the scheduler decides. At that moment every managed thread is paused, so the value is stable and depends only on the schedule.

The overloads that take a `CancellationToken` stay unsupported for now (`Hooks.Unsupported`). Cancelling a token runs its callbacks on the thread that cancels, so it could be modeled. But then every wait needs two reasons to wake, and nothing in the test programs needs it yet.

**Deadlock reports.** A `TWAIT` waits for the thread that runs the task, if the task was queued and its thread hasn't ended. A task made by an async method or a `TaskCompletionSource` has no such thread; its line says "which no thread is running". A blocked UI thread (section 5) with posted work it can't run says so: `T1 waits for task @4 at Form.Load:12, with 1 posted item it can't run until then`. That's the sync-over-async deadlock, and it gets the cycle `T1 -> T1`. Waiting on itself also covers a thread that holds a `SemaphoreSlim` permit and waits for it again inside an inlined continuation.

## 3. Async waits and timers

- **`Task.Delay(ms)`, `Task.Delay(TimeSpan)`.** These become a timer (PLAN-M2 section 2) whose callback completes a `TaskCompletionSource`. The delay is therefore a `START` of a timer thread, which fires at the virtual deadline. With a `CancellationToken`, the token's cancellation also completes the delay, as `TaskCanceledException`. The cancellation runs on the thread that cancels, and the timer is disposed.
- **`CancellationTokenSource.CancelAfter(...)`, `new CancellationTokenSource(int)`, `new CancellationTokenSource(TimeSpan)`.** These become a timer whose callback calls `Cancel()`. Calling `CancelAfter` again changes that timer, which is logged as `TCHANGE`.
- **`SemaphoreSlim.WaitAsync()`, `WaitAsync(int)`, `WaitAsync(TimeSpan)`.** The model gets a queue of async waiters next to its blocked threads. The call is the scheduling point `SWAITASYNC @n`, which is always enabled, since it never blocks. Making it a scheduling point lets other threads take or give back permits just before it, as they could on a real machine.
  - If a permit is free, the hook takes it and returns a completed task, just as `WaitAsync` does on the real semaphore.
  - Otherwise the event is `busy`, and the hook returns the task of a new `TaskCompletionSource`, added to the queue. With a timeout, a timer completes it with `false` and takes it off the queue.
  - On `Release`, a permit goes first to a waiting thread if there is one, as the real semaphore does, and otherwise to the oldest async waiter. The model then completes that waiter's task with `true`.

  The real semaphore isn't used for async waits at all, so its count has to stay equal to the model's: an async waiter that gets a permit takes it from the real semaphore with `Wait(0)`.

## 4. Thread pool

`ThreadPool.QueueUserWorkItem(callback)`, `QueueUserWorkItem(callback, state)`, `QueueUserWorkItem<TState>(...)` and the `Unsafe` versions queue the callback to the run's scheduler as a task. A pool work item and a `Task.Run` look the same in the log, apart from the site. `RegisterWaitForSingleObject` stays unsupported.

## 5. UI threads

`RaceFinder.UiThread` is a thread with a message loop and a single-threaded `SynchronizationContext`, which works in a run and outside one:

```csharp
var ui = UiThread.Start(() => form.Load());   // runs on the UI thread, with its context installed
ui.Post(() => form.Click());                  // queues more work, like BeginInvoke
ui.Stop();                                    // the loop ends once its queue is empty
ui.Join();
```

- The loop is a managed thread. Waiting for work is the scheduling point `LOOP`, which is enabled once the queue isn't empty or `Stop` was called. Each item runs to its end, or to its next scheduling point, before the loop takes the next one.
- `Post` from any thread is the non-decision event `POST`, with the UI thread as its target. `Send` from another thread posts the item and waits for it to finish (`TWAIT` on an internal task). On the UI thread itself, `Send` runs the item in place.
- An `await` on the UI thread captures the UI context, so its continuation is posted back to the UI thread, as in WinForms or WPF. The framework runs it inline instead when the task completes on the UI thread itself; that's the framework's rule, not a decision.
- An exception that escapes a posted item fails the run on the UI thread, as an unhandled exception in a UI event handler would crash the app.

This doesn't drive real WinForms or WPF controls. Those need a real message loop and handles. It gives code written against `SynchronizationContext` the same one-thread-at-a-time behaviour, so UI-thread bugs (sync-over-async deadlocks, a handler re-entered while it awaits) can be found in a test.

## 6. Async programs

```csharp
public interface IAsyncConcurrentProgram
{
    /// Runs on T0. Start work, await it, check the result; throw to report a failure.
    Task RunAsync();
}
```

`Finder.Explore` and `Finder.Replay` get overloads that take a `Func<IAsyncConcurrentProgram>`. `T0` calls `RunAsync()` and then waits for its task with `TWAIT`. A run passes when that task completes and every other non-timer thread has ended. If the task faults, the run fails with the task's exception, on the thread that threw it. An unobserved faulted task (fire and forget) isn't a failure in .NET, and it isn't one here either; section 10 explains why.

## 7. Log format, version 3

- **Events:** `QUEUE` (non-decision; target `T5 task @3`), `CONT` (non-decision, with the choice `inline` or `queue`), `TWAIT`, `TWAITALL`, `TWAITANY`, `SWAITASYNC` (with `busy` when it queues), `POST` (non-decision; target the UI thread), `LOOP`.
- **Choice:** `inline` and `queue` on `CONT`, and `index <i>` on a `TWAITANY` that returns.
- `LogReader` reads versions 1 to 3, and `LogWriter` writes version 3. No Milestone 1 or 2 event changes, and the golden logs change only in their version line.

**Strategies.** `IStrategy` gets `bool PickInline(ManagedThread current)`. `RandomStrategy` draws a coin from its `Random`, and `ReplayStrategy` takes the logged choice. `PctStrategy` draws too: PCT's guarantees are about thread priorities, and inlining is a separate yes-or-no per continuation, so a fair coin keeps both outcomes possible at every depth. It draws from its own `Random`, seeded from the run seed, so adding inline decisions doesn't change which threads PCT picks.

## 8. Rewriter

New mappings in `HookSet`:

- `Task.Run`, all overloads, including the ones taking a `CancellationToken` → `TaskRun`, queued to the run's scheduler with the same options `Task.Run` uses (`DenyChildAttach`, and `Unwrap` for the `Func<Task>` overloads)
- `TaskScheduler.Default` getter → `TaskSchedulerDefault`
- `Task.ConfigureAwait(bool)`, `Task<T>.ConfigureAwait(bool)` and the `ConfigureAwaitOptions` overloads → `TaskConfigureAwait`. These are instance methods called on the task, a class, so no `ref` is involved.
- `Task.Wait` overloads, `Task<T>.Result`, `Task.WaitAll`, `Task.WaitAny`, and `GetResult` on `TaskAwaiter`, `TaskAwaiter<T>`, `ConfiguredTaskAwaitable.ConfiguredTaskAwaiter` and `ConfiguredTaskAwaitable<T>.ConfiguredTaskAwaiter` → `TaskWait*`. The awaiters are structs, so this uses the `ref` matching from Milestone 2.
- `Task.Delay` overloads → `TaskDelay`
- `CancellationTokenSource` constructors with a delay, and `CancelAfter` → `Cts*`
- `SemaphoreSlim.WaitAsync()`, `(int)`, `(TimeSpan)` → `SemaphoreWaitAsync`
- `ThreadPool.QueueUserWorkItem` and `UnsafeQueueUserWorkItem` overloads → `ThreadPoolQueue`

Removed from the unsupported list: `Task.Run`, `Task.Start`, `Task.Wait`, `WaitAll`, `WaitAny`, `Task.Delay`, `Task<T>.Result`, `TaskAwaiter.GetResult`, `TaskFactory.StartNew`, `ThreadPool.QueueUserWorkItem`, and `SemaphoreSlim.WaitAsync` without a token. Added: `Task.WaitAsync`, the `ValueTask` and `ValueTask<T>` blocking members (`Result`, `GetAwaiter().GetResult()` on a pending `ValueTask`), `Task.Delay(TimeSpan, TimeProvider)`, `PeriodicTimer.WaitForNextTickAsync`.

## 9. Test programs

There are seven new pairs. Each correct program is the fixed version of the buggy one in its row. The async ones implement `IAsyncConcurrentProgram`.

| Buggy | Bug | Expected | Correct |
|---|---|---|---|
| `AsyncLostUpdate` | two `Task.Run`s read a counter, `await Task.Yield()`, then write it back | `FAIL_EXCEPTION` | `AsyncLocked` (`SemaphoreSlim.WaitAsync`) |
| `SyncOverAsync` | a UI handler calls `LoadAsync().Result`, and `LoadAsync`'s continuation needs the UI thread | `FAIL_DEADLOCK`, cycle T1→T1 | `AsyncAllTheWay` (the handler awaits) |
| `FireAndForget` | work started with `Task.Run` and never awaited; `RunAsync` reads its result | `FAIL_EXCEPTION` | `AwaitedWork` |
| `AsyncLazyRace` | `_load ??= LoadAsync()` from two tasks starts the load twice | `FAIL_EXCEPTION` | `AsyncLazyOnce` (`Interlocked.CompareExchange` on the task) |
| `WhenAnyTimeout` | `await Task.WhenAny(work, Task.Delay(100))`, then assumes the work finished | `FAIL_EXCEPTION` | `WhenAnyChecked` (looks at which task won) |
| `InlineContinuationDeadlock` | a `TaskCompletionSource` without `RunContinuationsAsynchronously` is completed while holding a `SemaphoreSlim`, and the awaiting code takes the same semaphore | `FAIL_DEADLOCK`, cycle T→T | `AsyncContinuation` (`RunContinuationsAsynchronously`) |
| `UiReentrancy` | a click handler awaits in the middle of an update, and a second click, posted meanwhile, runs the same handler on the half-updated state | `FAIL_EXCEPTION` | `UiGuarded` (the handler ignores clicks while one is running) |

**Tests:**

- **Buggy, correct, replay and determinism,** over all 40 programs, as in Milestone 2: random walk and PCT for each one, golden logs for the buggy ones, and 50 replays of each failure.
- **`TaskSchedulerTests`.** `TaskScheduler.Current` is the run's scheduler on every managed thread. `Task.Run`, `StartNew`, `ContinueWith`, `Task.Yield` and `ConfigureAwait(false)` all queue to it. Inlining happens only when the framework allows it, and both answers show up across seeds.
- **`TaskWaitTests`.**
  - `Wait`, `Result` and `GetResult` pause only for a task that isn't complete yet.
  - `WaitAny` returns the first complete index.
  - Timed waits time out on the virtual clock.
  - The reports name the thread running the task, or say no thread is.
- **`AsyncTimeTests`.**
  - `Task.Delay(60_000)` takes no real time.
  - `CancelAfter` cancels at its deadline.
  - A delay with a token ends early when the token is cancelled.
- **`WaitAsyncTests`.** Async waiters get permits in order, a waiting thread goes first, timeouts take a waiter off the queue, and the real semaphore's count matches the model's.
- **`UiThreadTests`.** Posts run in order. An `await` on the UI thread comes back to it. `Send` from the UI thread runs in place. An exception in a posted item fails the run. `UiThread` works outside a run.
- **`RewriteTests`.** The new mappings leave none of the hooked calls behind, and everything still behaves as without the tool outside a run.

**Run time.** Seven more pairs add about a minute and a half, at the Milestone 2 rate. To keep the suite near 5 minutes, the correct programs of Milestone 3 get 5,000 random runs instead of 10,000. The promise of finding every bug within 10,000 runs is unchanged.

## 10. Limits in Milestone 3

- `Parallel.For`, `ForEach` and `Invoke`. The calling thread takes part in the loop, and it waits inside framework code, which the scheduler can't see. These stay tool errors.
- `Channel<T>`, `Task.WaitAsync(TimeSpan)`, `PeriodicTimer` and other framework types that queue continuations to the pool themselves. They fail with the "thread pool thread" tool error from section 1, which names the site.
- `CancellationToken` overloads of waits, and `ValueTask`s backed by an `IValueTaskSource`.
- In a run, `TaskScheduler.Current` is never `Default`, and `Task.CurrentId` is never null. `IsThreadPoolThread` is false on task threads.
- A faulted task that nobody observes isn't a failure. .NET only reports it through `TaskScheduler.UnobservedTaskException`, after a garbage collection, which happens at no fixed time and so can't be part of a deterministic run.
- Real WinForms and WPF contexts aren't controlled; code that uses them needs `UiThread` in its tests.
- String hash codes are still randomized per process, and races on plain fields still can't be found.

## 11. Order of work

Each step is several commits, each of which builds, and `dotnet test` passes at the end of each step. Each step is one pull request.

1. Log format version 3: the new events and choices, reading versions 1 to 3, and the golden logs written again (version line only).
2. Model: task waits and their enabled rules, the timed versions, async semaphore waiters, and `PickInline` in the three strategies, with tests.
3. `RunTaskScheduler`: task threads, `QUEUE`, the inline decision, and every managed thread's body running as a task on it.
4. Hooks and rewriter: `Task.Run`, `TaskScheduler.Default`, `ConfigureAwait`, task waits and the thread pool.
5. `Task.Delay`, `CancellationTokenSource` timers, and `SemaphoreSlim.WaitAsync`.
6. `UiThread` and its context, and deadlock reports for task waits and UI queues.
7. `IAsyncConcurrentProgram`, and the `Finder` overloads.
8. The 14 new programs and their tests, and the golden logs.
9. Tick the Milestone 3 boxes in the README, and update its status.

## Done when

- Every buggy program of Milestones 1 to 3 fails as expected within 10,000 runs at seed 42, under the random walk and under PCT (`DeepOrder` under PCT only).
- No correct program fails or hits a tool error.
- `SyncOverAsync` and `InlineContinuationDeadlock` are reported with their cycle.
- A delay or timeout of any length takes no real time.
- Every failure replays 50 times, and the golden logs match on Linux and Windows in CI.
