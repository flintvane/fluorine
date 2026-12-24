# Fluorine performance benchmarks

Standalone console suite for register writes, queued actions, and static and reconfigured reactions. It is not part of `Fluorine.sln`, and it does not use xUnit or BenchmarkDotNet.

Run it from the repository root:

```text
dotnet run -c Release --project perf/Fluorine.Benchmarks -- [options]
```

The project targets `net10.0-windows` and references `Fluorine`, `Fluorine.Wpf`, `Fluorine.WinForms`, and `Fluorine.Blazor`. `UseWPF` and `UseWindowsForms` are on so the UI schedulers load. A Debug build of the solution is unaffected.

## Options

| Option | Meaning |
| --- | --- |
| `--scheduler <list>` | Comma-separated schedulers. Names: `thread`, `pooled`, `dispatcher` (alias `wpf`), `winforms` (alias `forms`), `puddle` (alias `wasm`), `circuit` (alias `blazor-server`). Default: all of them. This filter does not apply to A1 and A2. |
| `--filter <list>` | Comma-separated tokens. A benchmark runs when its id or its name contains any token (case-insensitive). `B2` matches `B2-10` and `B2-100`. `B1` does not match `B2`. |
| `--quick` | Smoke run: 2 measured rounds, 1 warmup round, about 15 ms per round. |
| `--rounds <n>` | Measured rounds (default 7, or 2 with `--quick`). Warmup stays 2, or 1 with `--quick`. |
| `--csv <path>` | CSV file, or a directory that receives `fluorine-benchmarks.csv`. Default: `perf/results/fluorine-benchmarks.csv` (relative to the current directory). |
| `--list` | Print the catalog and exit. |
| `--help` | Print usage and exit. |

An unknown option exits with code 2. A cell whose run count or observed value is wrong is printed as `ERROR` and the suite continues. The process exits with code 1 when any cell has status `error`. A scheduler that cannot be created, or whose health probe does not run, is `skipped` and does not produce numbers. Exit code 0 means every measured cell passed; skipped cells are allowed.

`perf/results/*.csv` is gitignored. The numbers are from the machine that ran the suite.

## How a round is measured

Before each benchmark the harness calls `GC.Collect`, `GC.WaitForPendingFinalizers`, and `GC.Collect` once. It does not collect between rounds.

Each benchmark is calibrated on the live scheduler. One untimed probe run lets the JIT settle. A second probe is timed and scaled toward 50 ms (15 ms with `--quick`). That scaled count is timed once more and scaled again, because the first probe is often colder than a steady round. The count is clamped per benchmark so a round cannot be tiny or huge. `B6` always walks at least 1000 registers, one full pass of the set. A clamp, or a scheduler that slows down after calibration, can leave a round shorter or longer than the target.

Warmup rounds are discarded. The reported time is the median of the measured rounds. The spread column is the minimum and maximum of those rounds. The CSV also has the first and third quartiles. Throughput is `1e9 / median nanoseconds`.

Values read and written are stored in `Sink.Last`, which is printed at the end, so a release build cannot delete the work.

## Waiting for a reaction

A reaction never runs inline. A register write queues it on its reactor's scheduler, and the harness waits until that run has happened.

The reaction increments an `Interlocked` counter. The benchmark thread watches it with `Volatile.Read`. It busy-spins for 256 steps (`Thread.SpinWait`), then calls `SpinWait.SpinOnce(-1)`. The `-1` argument never calls `Thread.Sleep(1)`. On the default Windows timer that sleep lasts about 10 ms and would replace the hand-off in the result. After the spin count is high, `SpinOnce(-1)` still yields and calls `Sleep(0)`, so a stalled UI pump does not peg a core until the 30 second timeout.

On a parked `ThreadScheduler` the queue round trip itself is a few microseconds (waking a thread out of `Monitor.Wait`). Detecting the counter afterwards is a short spin, well under a microsecond when the item has already finished, and a couple of microseconds when the waiter and the scheduler thread meet. That detection sits inside every per-operation wait (`A3`, `A3r`, `A4`, and every reaction update). Batch rows (`A3b`, `A3rb`) pay it once per batch, so it disappears into the per-operation figure.

`A4` uses `Scheduler.Run`. That method allocates a `ManualResetEventSlim` and waits on it inside the library, so the row includes that wait and that allocation.

If the counter passes the expected value, the cell fails. Coalescing cannot hide a missed run: the next write is issued only after the previous runs have been counted, and every write stores a new integer (an equal value would be ignored by the setter).

## What the columns mean

| Column | Meaning |
| --- | --- |
| Median | Median time per operation. An operation is one register write, one queued action, one `Run`, or one create-and-dispose, as the scenario name says. |
| /reaction | Median divided by the number of reaction runs that operation must cause. `-` when the scenario is not a reaction (`A1`–`A4`). Fan-out divides by N. The chain divides by its depth (10). |
| ops/s | Operations per second from the median. |
| spread | Minimum and maximum per-operation time across measured rounds. |
| B/op call | Median bytes allocated on the benchmark thread, from `GC.GetAllocatedBytesForCurrentThread`, divided by the operation count. |
| B/op sched | Same counter, sampled on the scheduler thread by a queued action before the timed section and another after it. Those two actions are outside the stopwatch. `n/a` when the scheduler has no single OS thread. |

`PooledScheduler` and `PuddleScheduler` run each item on the thread pool and may hop threads between items, so a before/after sample is not one thread's allocation. Their scheduler column is `n/a`.

Caller bytes include objects the benchmark thread allocates while posting work: the listener snapshot taken by a write (`new Reaction[count]`, including a write with no listeners), and the queued-action object inside `Scheduler.Queue`. Scheduler bytes include what the reaction allocates while it runs, such as the list built when a dependency stamp is stale.

A negative scheduler sample (a thread hop, or a counter that went backwards) is reported as `n/a` and the cell is still a time result. It is not a failed run.

## Scenarios

### A. Baseline and actions

| Id | What is timed |
| --- | --- |
| A1 | `Register<int>` write with no listeners. Once per process, not per scheduler. |
| A2 | `Register<int>` read outside a reaction. Once per process. |
| A3 | `Scheduler.Queue`: queue one action that bumps a counter, wait until it has run, repeat. |
| A3b | `Scheduler.Queue` of a batch, then one wait until the whole batch has run. |
| A3r | Same as A3 through `Reactor.Queue`. |
| A3rb | Same as A3b through `Reactor.Queue`. |
| A4 | `Scheduler.Run` from the benchmark thread, which is not the scheduler thread. |

### B. Static reactions

The dependency set does not change between measured runs.

| Id | What is timed |
| --- | --- |
| B1 | One register, one reaction. Per write. |
| B2-10 | One register, 10 reactions. The median is per write; `/reaction` divides by 10. |
| B2-100 | One register, 100 reactions. |
| B3-10 | One reaction reads 10 registers. Each update writes the next register in rotation. |
| B3-100 | One reaction reads 100 registers, same rotation. |
| B4 | A chain of 10 reactions. Each writes the next register. End to end, from the head write until the tail reaction has observed that value. |
| B5 | `Reactor.Add` of a reaction that reads one register, wait until that first run, `Dispose`, then a barrier so the detaching run has finished. One reused delegate, so the timed allocations are the reaction and its queue items. |
| B6 | 1000 registers, each with its own reaction. Updates walk them round robin. |

### C. Reconfigured reactions

The dependency set changes on essentially every run. Each row has a static twin with the same number of reads and a fixed dependency set, so the difference is the cost of reconfiguration.

| Id | What changes | Twin |
| --- | --- | --- |
| C1 | Reads a selector, then one of 8 alternatives. The selector changes on every update, so the alternative changes too. | C4a reads the selector and always alternative 0. |
| C2 | Reads 10 consecutive registers out of 32. The window advances by one on every update. The write hits the register that is leaving the window, which is still a dependency from the previous run. | C4b keeps the window on the first 10 and writes register 0. |
| C3 | Reads 1 register on even runs and 10 on odd runs. A non-register flag selects the width; register 0 is written every time. | C4c always reads all 10 and always writes register 0. |

C1 versus C4a, and C2 versus C4b, compare the same number of reads. C3 versus C4c does not: C3 is half one-read and half ten-read, while C4c is always ten. The delta table says so.

The harness checks the value the reaction observed (the written integer, a fan-in sum, the chain tail, the selected alternative, the window sum). A skipped read fails the cell because the other registers hold non-zero values.

## Schedulers

One scheduler is alive at a time. It is shut down from a background thread, then `WaitUntilFinished` (reached by reflection; it is internal) is called before the next scheduler is created. `PooledScheduler` allows only one instance, and `PuddleScheduler` derives from it, so that wait is required.

`Reactive.Shutdown` is not used. It shuts every scheduler down and does not wait for the caller.

| Key | How it is hosted |
| --- | --- |
| `thread` | `ThreadScheduler.CreateNew`. One background thread. |
| `pooled` | `PooledScheduler.CreateNew`. Thread-pool items, one at a time. |
| `dispatcher` | `DispatcherScheduler.CreateNew` on an STA thread that owns the dispatcher. |
| `winforms` | `WinFormsScheduler.CreateNew`. STA message loop, background thread. |
| `puddle` | Internal `PuddleScheduler.CreateNew(string)`, invoked by reflection on `Fluorine.Blazor`. Created on the benchmark thread. |
| `circuit` | Internal `CircuitScheduler`, constructed by reflection on a thread whose `SynchronizationContext` is a stand-in. That thread pulls posted callbacks from a `BlockingCollection` and runs them in order. |

Before any scenario, each scheduler runs a probe: one reaction, its initial run, one write, and a check that the reaction observed the write. If the probe throws, every scenario for that scheduler is skipped and no numbers are printed.

`PuddleScheduler.Execute` refuses any thread except the one that constructed the scheduler. The queue path does not use `Execute`. Queued reactions and actions run through `PooledScheduler`, on the desktop thread pool. The numbers are that path. They are not a browser measurement, and the suite never calls `Execute`. The creating thread is the process main thread and stays alive for the run.

`CircuitScheduler` is the real internal type. The loop is not a Blazor Server circuit. It is a single thread with the synchronization context the constructor captures. Items run on that thread, so the scheduler-byte column is meaningful here. On a real circuit the dispatcher may hop pool threads; this stand-in does not.

Dispatcher and WinForms times include the UI message pump: one posted turn per queued item.

## Caveats

- The suite runs on workstation GC unless the process is started with server GC. The header line records the runtime, the processor count, and which GC is active.
- Build with `-c Release`. A Debug build of this project measures the debug library.
- UI schedulers keep a foreground or message-loop thread. Shutdown has a 30 second timeout. A failed dispatcher shutdown can keep the process alive because that thread is not a background thread.
- Round-trip rows include waking a scheduler that is parked between items. Batch rows let the scheduler run while later items are still being queued, so they are lower per item.
- Reconfiguration allocates on the scheduler thread when a dependency stamp is stale. The time delta against the static twin can be smaller than the noise of a thread wake-up. The scheduler-byte column is the more stable signal for that cost. Compare medians from a default run (7 rounds), not from `--quick`.
- `B5` includes the barrier that waits for the detaching run, so it is slower than `Reactor.Add` alone.
- `A1` still allocates the listener snapshot on the writing thread when nothing is listening.
- Filter tokens are substrings. `--filter A3` also selects `A3b`, `A3r`, and `A3rb`.
