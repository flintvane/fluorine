# Fluorine performance benchmarks

Standalone console suite for register writes, queued actions, and static, reconfigured, and batched reactions. It is not part of `Fluorine.sln`, and it does not use xUnit or BenchmarkDotNet.

Run it from the repository root:

```text
dotnet run -c Release --project perf/Fluorine.Benchmarks -- [options]
```

The project targets `net10.0-windows` and references `Fluorine`, `Fluorine.Wpf`, `Fluorine.WinForms`, and `Fluorine.Blazor`. `UseWPF` and `UseWindowsForms` are on so the UI schedulers load. A Debug build of the solution is unaffected.

## Options

| Option | Meaning |
| --- | --- |
| `--scheduler <list>` | Comma-separated schedulers. Names: `thread`, `pooled`, `dispatcher` (alias `wpf`), `winforms` (alias `forms`), `puddle` (alias `wasm`), `circuit` (alias `blazor-server`). Default: all of them. This filter does not apply to A1 and A2. |
| `--filter <list>` | Comma-separated tokens. A benchmark runs when its id or its name contains any token (case-insensitive). `B2` matches `B2-10`, `B2-100`, `T-B2-10`, and `T-B2-100`. `B1` matches `B1` and `T-B1`, and does not match `B2`. `T-` matches every batched id. `T-B2` matches only the batched fan-out rows. |
| `--quick` | Smoke run: 3 measured rounds of 0.25 s, and 1 warmup round of at most 50 ms. An explicit `--rounds` or `--round-seconds` overrides that one setting. |
| `--rounds <n>` | Measured rounds (default 5, or 3 with `--quick`). Warmup stays 2, or 1 with `--quick`. |
| `--round-seconds <s>` | Target measured duration of each measured round. Default 1 second, or 0.25 seconds with `--quick`. |
| `--estimates <path>` | CSV of saved operations-per-second estimates. Default: `perf/ops-estimates.csv` (relative to the current directory). |
| `--no-save-estimates` | Read the estimates file and do not write it back. Cells still run. |
| `--csv <path>` | CSV file, or a directory that receives `fluorine-benchmarks.csv`. Default: `perf/results/fluorine-benchmarks.csv` (relative to the current directory). |
| `--list` | Print the catalog and exit. |
| `--help` | Print usage and exit. |

An unknown option exits with code 2. A cell whose run count or observed value is wrong is printed as `ERROR` and the suite continues. The process exits with code 1 when any cell has status `error`. A scheduler that cannot be created, or whose health probe does not run, is `skipped` and does not produce numbers. Exit code 0 means every measured cell passed; skipped cells are allowed.

`perf/results/*.csv` is gitignored. The numbers are from the machine that ran the suite.

## How a round is measured

Before each benchmark the harness calls `GC.Collect`, `GC.WaitForPendingFinalizers`, and `GC.Collect` once. It does not collect between rounds.

Each measured round lasts about `--round-seconds` (default 1 second, or 0.25 seconds with `--quick`). The default is 5 rounds, so the reported median is the middle of five one-second samples. Rounds of a few hundred milliseconds get swallowed by GC and OS hiccups; a full second leaves that noise as a fraction of the sample. `--quick` uses 3 rounds.

A default run measures 5 seconds per cell. The catalog is about 180 cells, so the timed work is about 15 minutes. Startup, the forced collection before each cell, and warmup add to the wall clock. The first time a cell is seen, calibration adds more timed passes, so that run is longer. `--quick` measures 0.75 seconds per cell.

Warmup rounds are discarded. There are 2 by default and 1 with `--quick`. Each one runs at most 50 ms of iterations (or the whole round, when `--round-seconds` is shorter than that), so warmup does not add seconds per cell.

The iteration count comes from a saved operations-per-second estimate for that scenario and scheduler:

```text
opsPerRound = max(minOps, round(opsPerSecond * roundSeconds))
```

The hot loop does not read the clock. It runs exactly `opsPerRound` operations. Reported latency, throughput, and allocations are measured from those rounds. The estimate is never copied into the result.

`B6` always walks at least 1000 registers, one full pass of the set. A round that hits a safety cap, or a scheduler that slows down after the count was chosen, can finish shorter or longer than the budget. The progress line prints the median round duration and how the count was chosen: `estimate` (saved rate), `calibrated` (this run probed), `capped` (a safety cap reduced the count), or `min` (the scenario minimum raised it). The report ends with how many measured rounds landed within 25% of the budget.

The reported time is the median of the measured rounds. The spread column is the minimum and maximum of those rounds. The CSV also has the first and third quartiles. Throughput is `1e9 / median nanoseconds`.

Values read and written are stored in `Sink.Last`, which is printed at the end, so a release build cannot delete the work.

## Ops/second estimates

`perf/ops-estimates.csv` stores one row per scenario and scheduler. The file is tracked. Commit it and share it so the next machine can size rounds without calibrating. `perf/results/.gitignore` ignores `*.csv`, which is why the result tables stay under `perf/results/` and this file does not. A run rewrites the estimates when a cell finishes cleanly, so `perf/ops-estimates.csv` shows up in `git status` afterwards. Default and `--quick` runs share it. The rate does not depend on the time budget: `--quick` only changes how many operations that rate is multiplied by.

Rows are sorted by scheduler, then scenario, and numbers use invariant culture, so a later run changes values without reordering the file.

```text
scenario,scheduler,ops_per_second
A1,baseline,16809245.36
B1,ThreadScheduler,137083.25
```

The scheduler column is the host name printed in the report (`baseline`, `ThreadScheduler`, `PooledScheduler`, `DispatcherScheduler`, `WinFormsScheduler`, `PuddleScheduler`, `CircuitScheduler`). `--estimates <path>` reads and writes a different file. `--no-save-estimates` reads the file and leaves it unchanged.

A missing file, an empty file, or a file with no usable rows is treated as no estimates. The run continues and calibrates. Lines that are not valid rows are skipped. A positive finite number is required. Rows for cells that `--filter` or `--scheduler` left out are kept. The file is rewritten at the end of the run.

On the first run of a cell there is no estimate. The harness runs a short untimed probe so the JIT settles, then times a probe and turns that rate into an iteration count. It repeats that timed scale up to three times, and stops early when the next count is within 10% of the count just timed, because the short probe is often colder than a steady round. Measured rounds use the corrected count. There is still no clock check inside the hot loop.

After a cell finishes with status `ok`, its saved rate becomes the measured operations per second. When a rate was already saved, the update is `0.5 * old + 0.5 * measured`. Failed and skipped cells do not update the file. The measured rate is `1e9 / median nanoseconds` from the rounds just run, which is the rate that predicts the median round duration.

## Safety caps

There is no per-scenario cap whose job is to keep a default run short. Two bounds remain.

The run counter and the integers written into registers are 32-bit. Each round is capped so one calibration pass, the warmup passes, and the measured rounds stay under half of `int.MaxValue`. The cap is `int.MaxValue / 2 / passes / max(1, reactionsPerOp)`, where `passes` is `1 + warmup + rounds`. With the default 2 warmup rounds and 5 measured rounds that is about 134 million operations for a one-reaction row, about 13 million for a chain of 10, and about 1.3 million for a 100-reaction fan-out.

`B5` creates a reaction on every operation and disposes it before the next add, so only one reaction is live. A bad estimate must not ask one round to allocate millions of those objects, so `B5` is also capped at 1,000,000 operations per round. At rates this suite has measured, a one-second round is tens of thousands of operations on `ThreadScheduler` and about 500,000 on `CircuitScheduler`, under that cap. Other per-operation allocations (queue nodes, the listener snapshot taken by a write) are released as the round runs and have no separate cap. The overflow guard still limits them. Warmup is shorter than a measured round, so the guard, which counts each warmup as a full pass, is a little tighter than the iterations a cell actually runs.

## Waiting for a reaction

A reaction never runs inline. A register write queues it on its reactor's scheduler, and the harness waits until that run has happened.

The reaction increments an `Interlocked` counter. The benchmark thread watches it with `Volatile.Read`. It busy-spins for 256 steps (`Thread.SpinWait`), then calls `SpinWait.SpinOnce(-1)`. The `-1` argument never calls `Thread.Sleep(1)`. On the default Windows timer that sleep lasts about 10 ms and would replace the hand-off in the result. After the spin count is high, `SpinOnce(-1)` still yields and calls `Sleep(0)`, so a stalled UI pump does not peg a core until the 30 second timeout.

On a parked `ThreadScheduler` the queue round trip itself is a few microseconds (waking a thread out of `Monitor.Wait`). Detecting the counter afterwards is a short spin, well under a microsecond when the item has already finished, and a couple of microseconds when the waiter and the scheduler thread meet. That detection sits inside every per-operation wait (`A3`, `A3r`, `A4`, and every round-trip reaction update). Batch rows (`A3b`, `A3rb`, and every `T-` reaction row) pay it once per batch, so it disappears into the per-operation figure.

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

Caller bytes include objects the benchmark thread allocates while posting work: the listener snapshot taken by a write (`new Reaction[count]`, including a write with no listeners), and the queued-action object inside `Scheduler.Queue`. On a batched reaction row the write runs inside the scheduler action, so that snapshot is allocated on the scheduler thread and shows up in the scheduler column instead. Scheduler bytes also include what the reaction allocates while it runs, such as the list built when a dependency stamp is stale.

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
| C3 | Alternates 1 read and 11 reads. A non-register flag selects the width; register 0 is written every time. The average is 6. | C4c always reads 6 registers and always writes register 0. |

C1 versus C4a, C2 versus C4b, and C3 versus C4c compare the same number of reads. C3 alternates, so a round averages 6 when the update count is even, and a fraction over 6 when it is odd (the first measured update is the 11-read one). C4c reads 6 on every run. The delta table says so. `T-C3` and `T-C4c` use the same widths.

The harness checks the value the reaction observed (the written integer, a fan-in sum, the chain tail, the selected alternative, the window sum). A skipped read fails the cell because the other registers hold non-zero values.

### T. Batched throughput

These rows repeat a static or reconfigured scenario, but the updates run inside one action queued on the scheduler. The harness waits once, when that action returns. There is no per-update thread hand-off and no per-update wake-up.

Each update writes a new value, which queues the reactions that read that register, then runs those reactions inline before the next write. Runs are not coalesced. After every update the run count must have increased by exactly the number of reactions, and the observed value is checked the same way as the round-trip row. A mismatch fails the cell.

On `ThreadScheduler`, `PooledScheduler`, `DispatcherScheduler`, `WinFormsScheduler`, and `CircuitScheduler` the inline run is `Reaction.Execute`. That is legal because the action is on the scheduler's thread and no reaction is recording. `Execute` takes the place of the run the write just queued.

`PuddleScheduler.Execute` accepts only the thread that created the scheduler. Queued items run on the thread pool, so `Execute` would throw there. The puddle batch drops that queued run with `Requeue` and calls `Reaction.Run`, which is the run the pool pump would have performed, still inside the one pool turn. `Fluorine` and `Fluorine.Blazor` grant `InternalsVisibleTo` to `Fluorine.Benchmarks` for this, and for constructing the internal schedulers. The benchmark does not use reflection.

The median is per update. Fan-out and the chain also report `/reaction`, the median divided by the runs that update caused. The iteration count is the shared estimate sized to the round budget, same as the other rows. Batched rows are fast, so a round contains many more updates than the round-trip row of the same scenario.

| Id | What is timed | Round-trip twin |
| --- | --- | --- |
| T-B1 | One register, one reaction, run inline. | B1 |
| T-B2-10 | One register, 10 reactions, each run inline. | B2-10 |
| T-B2-100 | One register, 100 reactions. | B2-100 |
| T-B3-10 | One reaction reads 10 registers. Each update writes the next register, then runs the reaction inline. | B3-10 |
| T-B4 | Chain of 10. The head write runs, then each following reaction runs inline, in order. | B4 |
| T-C1 | Batched C1. The selector changes on every update. | T-C4a reads the selector and always alternative 0. |
| T-C2 | Batched C2. The window advances on every update. | T-C4b keeps the window on the first 10. |
| T-C3 | Batched C3. Alternates 1 and 11 reads (average 6). | T-C4c always reads 6. |
| T-C4a, T-C4b, T-C4c | Batched static twins of T-C1, T-C2, and T-C3. | C4a, C4b, C4c are the round-trip versions. |

The report prints a throughput table of batched reconfigured rows minus their batched static twins, as an absolute median and a percent, next to the same table for the round-trip pairs.

## Schedulers

One scheduler is alive at a time. It is shut down from a background thread, then `WaitUntilFinished` is called before the next scheduler is created. That method is internal. `Fluorine` exposes it to this assembly with `InternalsVisibleTo`; the call is direct. `PooledScheduler` allows only one instance, and `PuddleScheduler` derives from it, so that wait is required.

`Reactive.Shutdown` is not used. It shuts every scheduler down and does not wait for the caller.

| Key | How it is hosted |
| --- | --- |
| `thread` | `ThreadScheduler.CreateNew`. One background thread. |
| `pooled` | `PooledScheduler.CreateNew`. Thread-pool items, one at a time. |
| `dispatcher` | `DispatcherScheduler.CreateNew` on an STA thread that owns the dispatcher. |
| `winforms` | `WinFormsScheduler.CreateNew`. STA message loop, background thread. |
| `puddle` | Internal `PuddleScheduler.CreateNew(string)`, called directly. `Fluorine.Blazor` exposes it with `InternalsVisibleTo`. Created on the benchmark thread. |
| `circuit` | Internal `CircuitScheduler`, constructed directly on a thread whose `SynchronizationContext` is a stand-in. That thread pulls posted callbacks from a `BlockingCollection` and runs them in order. |

Before any scenario, each scheduler runs a probe: one reaction, its initial run, one write, and a check that the reaction observed the write. If the probe throws, every scenario for that scheduler is skipped and no numbers are printed.

`PuddleScheduler.Execute` refuses any thread except the one that constructed the scheduler. Queued reactions and actions run through `PooledScheduler`, on the desktop thread pool. Round-trip numbers are that path. Batched puddle rows stay on that path: one pool turn unschedules each triggered run and calls `Reaction.Run`. They are not a browser measurement. The creating thread is the process main thread and stays alive for the run.

`CircuitScheduler` is the real internal type. The loop is not a Blazor Server circuit. It is a single thread with the synchronization context the constructor captures. Items run on that thread, so the scheduler-byte column is meaningful here. On a real circuit the dispatcher may hop pool threads; this stand-in does not.

Dispatcher and WinForms times include the UI message pump: one posted turn per queued item.

## Caveats

- The suite runs on workstation GC unless the process is started with server GC. The header line records the runtime, the processor count, and which GC is active.
- Build with `-c Release`. A Debug build of this project measures the debug library.
- UI schedulers keep a foreground or message-loop thread. Shutdown has a 30 second timeout. A failed dispatcher shutdown can keep the process alive because that thread is not a background thread.
- Round-trip rows include waking a scheduler that is parked between items. Action batch rows (`A3b`, `A3rb`) let the scheduler run while later items are still being queued, so they are lower per item. Reaction batch rows (`T-`) do every update inside one queued action and run each reaction inline, so the per-update figure drops the wake-up.
- Reconfiguration allocates on the scheduler thread when a dependency stamp is stale. On a round-trip row the time delta against the static twin can be smaller than the noise of a thread wake-up, and the scheduler-byte column is the more stable signal. On a batched row the wake-up is paid once per batch, so the time delta is easier to see. Compare medians from a default run (5 rounds of about 1 second), not from `--quick`.
- `--quick` writes the same estimates file as a default run. A 0.25 s round can read slightly slower because fixed per-round work is spread over fewer operations, so the moving average can nudge the next default round a little above 1 second until a default run pulls it back.
- Filter tokens are substrings. `--filter A3` also selects `A3b`, `A3r`, and `A3rb`. `--filter B1` also selects `T-B1`. `--filter T-` selects every batched row.
- `B5` includes the barrier that waits for the detaching run, so it is slower than `Reactor.Add` alone.
- `A1` still allocates the listener snapshot on the writing thread when nothing is listening.
