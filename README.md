# csharp-race-finder

[![CI](https://github.com/FaridSharaf/csharp-race-finder/actions/workflows/ci.yml/badge.svg)](https://github.com/FaridSharaf/csharp-race-finder/actions/workflows/ci.yml)

A tool that finds race conditions and deadlocks in C# code by taking control of when each thread runs, trying many different orders, and saving the exact order of any run that fails so it can be replayed step by step.

## Why I'm building this

I've spent years on desktop apps where the worst bugs were the ones that showed up once a week on a customer's machine and never on mine. Most of them were two or three threads touching the same state in an order nobody planned for. Normal tests run the same lucky order every time, and adding sleeps or running a test 1,000 times only finds the easy ones.

What I want is something that treats thread order as an input: pick an order on purpose, run it, and if it fails, give me that exact order back so I can replay it as many times as I need while I fix the bug.

## How it works (plan)

1. **Take control of scheduling.** A rewriter changes the compiled assemblies before the tests run, so that every point where threads can affect each other (`lock` and `Monitor`, `System.Threading.Lock`, `SemaphoreSlim`, `ReaderWriterLockSlim`, `ManualResetEventSlim`, `volatile` reads and writes, `Interlocked`, `Monitor.Wait`/`Pulse`, thread start and join, sleeps, timers and clocks, and later tasks and `async`/`await`) goes through a scheduler first. Only one thread runs at a time, and the scheduler decides which one.
2. **Search orders on purpose.** A seeded search picks orders using random walks and priority-based search (PCT), which is good at bugs that need a few threads to line up in one exact order deep into a run. The same seed always gives the same orders.
3. **Record and replay.** Every run is saved as a list of scheduling decisions. A failing run replays to the same line every time, even when hash codes or the clock would normally change between runs.
4. **Explain the failure.** A browser viewer shows one lane per thread, lets you step back and forth through the run, and highlights the two operations that clashed.

## Hard cases I'm designing for from the start

- bugs that need three threads in one exact order, deep into a long run
- code that sleeps or waits on timers (time is virtual and controlled by the scheduler)
- runs that only stay the same if hash codes and the system clock are pinned
- deadlocks across `lock` blocks and `SemaphoreSlim` mixed together

## How I'll know it works

A test suite of small C# programs, half with planted concurrency bugs and half correct:

- every planted bug is found within 10,000 tries
- zero bugs reported in the correct programs
- every failing run replays to the same line, every time
- the same seed gives identical results across runs and machines

## Status

Milestones 1 and 2 are done. The scheduler now also controls `System.Threading.Lock`, `SemaphoreSlim`, `ReaderWriterLockSlim`, `ManualResetEventSlim`, `Thread.Sleep`, timers and the clocks a program reads, all on virtual time, and it can search with PCT as well as random walks. All 13 planted bugs in the test programs are found within 10,000 runs, the 13 correct programs pass, every failure replays from its log, and a deadlock report names the lock cycle and where each lock was taken. One planted bug needs three threads to line up deep into the run: PCT finds it, and a random walk misses it in 10,000 runs. Next is Milestone 3, tasks and async.

## Roadmap

**Milestone 1: controlled scheduler**
- [x] rewriter that routes `lock`/`Monitor`, `Monitor.Wait`/`Pulse`, thread start/join, `volatile` access and `Interlocked` through the scheduler
- [x] one-thread-at-a-time scheduler with seeded random choice
- [x] run log of every scheduling decision, and replay from a log
- [x] first 10 test programs (5 buggy, 5 correct) with xUnit tests around them
- [x] CI on GitHub Actions

**Milestone 2: smarter search**
- [x] PCT search with bug depth as a setting
- [x] `SemaphoreSlim`, `ReaderWriterLockSlim`, `ManualResetEventSlim` and `System.Threading.Lock`
- [x] virtual time for `Thread.Sleep`, timed waits and timers
- [x] deadlock detection with the lock cycle in the report

**Milestone 3: tasks and async**
- [ ] control `Task.Run`, the thread pool and `await` continuations
- [ ] `Task.Delay` on virtual time, and a controlled `SynchronizationContext` for UI-thread code

**Milestone 4: viewer**
- [ ] browser viewer with thread lanes, stepping, and the clashing pair highlighted
- [ ] shrinking a failing run to the shortest order that still fails

**Milestone 5: real code**
- [ ] xUnit integration so any test can run under the finder
- [ ] run it against open-source .NET libraries with known past concurrency bugs and write up what it finds
- [ ] full suite of 50 buggy and 50 correct programs

## Related work

Ideas here come from systematic concurrency testing research (PCT in particular) and from Microsoft's Coyote, which brought controlled scheduling to .NET. This project focuses on explaining a failure: a step-by-step view with one lane per thread and the clashing operations highlighted, on top of a replay that lands on the same line every time.

## Building

.NET 10 SDK.

```
dotnet test
```

`dotnet test` builds everything, rewrites the test programs and runs the tests, which takes about 5 minutes: each correct program has to pass 10,000 runs. To search with PCT in your own tests, pass `new ExploreOptions { Search = SearchKind.Pct, BugDepth = 3 }` to `Finder.Explore`. A failing run's log is written to `race-finder-logs/` next to the test output; set `RACEFINDER_LOG_DIR` to keep the logs of every test somewhere else. After changing a test program on purpose, run once with `RACEFINDER_UPDATE_GOLDEN=1` to update the golden logs.

## License

MIT
