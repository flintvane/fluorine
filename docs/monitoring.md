# Monitoring a live Fluorine application (design draft, phase 1)

Status: design draft on branch `monitor`. Nothing in the core library emits events yet.
This document lists the hook points in the C# library, proposes the protobuf protocol
(`src/Fluorine.Monitoring/monitor.proto`) and the hook interface, and ends with open questions.

Goal: put a hook at every relevant place in the library so that a running application can emit a
stream of protobuf messages describing its reactions, registers, listeners (dependencies) and
triggers, and a separate tool can watch that stream.

## 1. What the library does today, in monitoring terms

- A **register** (`Register`, `Register<T>`, every reactive collection, and the internal shadow
  registers `Unregister` / `LockedUnregister` that collections create per key, index or item) keeps a
  `HashSet<Reaction> _listeners`.
- A **reaction** belongs to one **reactor**, which belongs to one **scheduler**. It keeps
  `Dictionary<Register, int> _deps`: the registers it depends on, each stamped with the run number in
  which it was last read.
- A **read** (`Register.RecordRead`) goes to `Reaction.Subscribe` of the recording reaction on the
  current scheduler. The first read of a register in a run stamps it; the first stamp ever adds the
  reaction as a listener of the register.
- A **write** to `Register<T>.Value` (or `SetValue`) compares with `object.Equals`. An equal value
  stores nothing and triggers nothing. A different value is stored and `TriggerReactions` is called.
  Collections call `RecordRead` and `TriggerReactions` themselves, on the collection and on its shadow
  registers.
- A **trigger** never runs a reaction. `Reaction.Trigger` calls `Reactor.ModifyQueuePos`, which calls
  `Scheduler.Requeue`. `Requeue` merges a `TimingChange` (start time, suspension) into the reaction's
  timing and pushes, moves or removes the reaction in the scheduler's heap.
- The scheduler loop takes a due item with `Dequeue` and runs it with `RunObject`: a reaction runs
  through `Reaction.Run`, an action through `Reactive.SafeInvoke`. At the end of a run,
  `UnsubscribeStale` drops the dependencies that were not read again.
- `Reaction.Execute` runs a reaction inline through `Scheduler.Execute` and `Reaction.NestedRun`.
- `Reaction.Pause` stops recording through `Scheduler.PauseRecording` / `ContinueRecording`.
- `Reaction.Dispose` clears the lambda and queues one detaching run (`TimingChange.Immediate`) that
  reads nothing, so the reaction unsubscribes from everything.
- Exceptions from reactions and queued actions go to `Reactive.OnUnhandledException`.
- Shutdown: `Scheduler.Shutdown` sets finishing and calls `InitiateShutdown`; the loop ends in
  `FinishShutdown`, which clears the queue and disposes all reactors of the scheduler.
- Weak reactors (`keepAlive: false`) are held by the scheduler only through a
  `WeakReference<Reactor>`. Dead handles are pruned in `TryAddReactor` when the weak set has doubled,
  and a queued `WeakReaction` whose reaction is gone is skipped in `Dequeue`. There are no finalizers.

Names: `Register.Name`, `Reaction.Name` and `Reactor.Name` exist for logs and debugging. The source
generator does not set `Register.Name` on the registers it creates for `[Reactive]` properties.
`AddReactiveMethods`, `AutoNotify` and `FormsReactor` name their reactions after the method or property.
Schedulers have no common `Name`: `ThreadScheduler`, `DispatcherScheduler` and `WinFormsScheduler` name
their thread, `PooledScheduler` and the Blazor circuit scheduler have a `Name` property.

## 2. Hook points

"Hot" marks a path that runs on every read, write or trigger of a busy application.

| # | File | Method | What happens there | Monitor event(s) | Hot |
|---|------|--------|--------------------|------------------|-----|
| 1 | Register.cs | `Register` constructor (implicit today; add an explicit one) | a signal register, collection or subclass is created | `RegisterCreated` (kind signal / collection / custom) | no |
| 2 | Register.cs | `Register<T>` constructors | a value register is created with its initial value | `RegisterCreated` (kind value, optional initial snapshot) | no |
| 3 | Unregister.cs | `Unregister` constructors | a collection creates a shadow register for a key, index or item | `RegisterCreated` (kind shadow, owner, key) | no |
| 4 | Register.cs | `Register.Name` setter (new) | a register gets a name | `RegisterNamed` | no |
| 5 | Register.cs | `Register.RecordRead` | a read is offered to the recording reaction | `ReadRecorded` (only with the reads category on) | **yes** |
| 6 | Reaction.cs | `Reaction.Subscribe`, new-entry branch | the register was not a dependency: `register.AddListener(this)` | `DependencyAdded` | **yes** |
| 7 | Reaction.cs | `Reaction.Subscribe`, existing-entry branch | already a dependency; stamped for this run | none (or `ReadRecorded`) | **yes** |
| 8 | Reaction.cs | `Reaction.UnsubscribeStale` | dependencies not read in this run are removed | `DependencyRemoved` (stale), counts in `ReactionFinished` | per run |
| 9 | Reaction.cs | `Reaction.UnsubscribeStale(0)` from dispose / shutdown | all dependencies removed | `DependencyRemoved` (disposed / shutdown) | no |
| 10 | Unregister.cs | `Unregister.RemoveListener` | a shadow register loses its last listener and is dropped by its collection | `DependencyRemoved` (unlistened) | no |
| 11 | Register.cs | `Register<T>.Write(newValue, snapshot)`, equal branch | equal value: nothing stored, nothing triggered | `RegisterWritten` with `changed = false` (optional, off by default) | **yes** |
| 12 | Register.cs | `Register<T>.Write(newValue, snapshot)`, changed branch | value stored, then `TriggerReactions` | `RegisterWritten` with `changed = true`, old/new snapshot if enabled | **yes** |
| 13 | Register.cs | `Register<T>.StoredValue` setter | stored without compare and without trigger | `RegisterWritten` (changed, no trigger) if wanted | no |
| 14 | Register.cs | `Register.TriggerReactions` | every listener is triggered, under the register lock | `RegisterTriggered` (register, listener ids) | **yes** |
| 15 | Reactor.cs | `Reactor` constructor (`Scheduler, bool`) | reactor created on a scheduler, keepAlive known | `ReactorCreated` | no |
| 16 | Reactor.cs | `Reactor.Add(name, lambda)` | reaction created and its first run queued | `ReactionCreated`, then `ReactionQueued` (initial) | no |
| 17 | Reactor.cs | `Reactor.Computed` | reaction that writes a register | `ReactionCreated` (kind computed, computed register) | no |
| 18 | Reactor.cs | `Reactor.When` | one-shot reaction that disposes itself | `ReactionCreated` (kind when) | no |
| 19 | Reactor.cs | `Reactor.AddReactiveMethods` | one reaction per `[Reactive]` method, named after it | `ReactionCreated` (kind method) | no |
| 20 | Reactor.cs | `Reactor.Queue` (both overloads) | user action queued through the reactor | `ActionQueued` | no |
| 21 | Reactor.cs | `Reactor.Dispose` / `DisposeFromShutdown` | all reactions disposed, reactor removed from scheduler | `ReactorDisposed` | no |
| 22 | Reactor.cs | `Reactor.Clear` | all reactions disposed, reactor stays | `ReactorCleared` | no |
| 23 | Reactor.cs | `Reactor.Execute` | inline run requested | `ReactionExecuted` | no |
| 24 | Reaction.cs | `Reaction` constructor | reaction object created | covered by 16 | no |
| 25 | Reaction.cs | `Reaction.Trigger(ts)` | manual or delayed trigger, or `RunAfter` from inside | cause for `ReactionQueued` (manual / self run after) | per trigger |
| 26 | Reaction.cs | `Reaction.Suspend(duration)` | suspension set or extended (`RunNotBefore`) | cause for `ReactionQueued` (timing only / moved later) | no |
| 27 | Reaction.cs | `Reaction.Dispose` | lambda cleared, detaching run queued | `ReactionDisposed` | no |
| 28 | Scheduler.cs | `Scheduler.Requeue` | timing merged; reaction queued, moved, unscheduled or ignored | `ReactionQueued` with `QueueChange`, due times | **yes** |
| 29 | Scheduler.cs | `Scheduler.Dequeue` | due item taken; timing reset; dead weak reaction skipped | turn start (see 31); skipped weak reaction | per item |
| 30 | Scheduler.cs | `Scheduler.Queue(delay, action)` | action pushed on the heap | `ActionQueued` | no |
| 31 | Scheduler.cs | `Scheduler.RunObject` | one item runs: reaction or action | `SchedulerTurnStarted` / `SchedulerTurnFinished` | per item |
| 32 | Reaction.cs | `Reaction.Run` | scheduled run starts; run count incremented | `ReactionStarted` | per run |
| 33 | Reaction.cs | `Reaction.Run` catch | lambda threw; reported as unhandled | `ReactionException` | rare |
| 34 | Reaction.cs | `Reaction.Run` finally | stale dependencies removed, run ends | `ReactionFinished` (duration, kept/dropped) | per run |
| 35 | Reaction.cs | `Reaction.NestedRun` | inline run through `Execute` | `ReactionStarted` / `ReactionFinished` with `nested = true` | no |
| 36 | Scheduler.cs | `Scheduler.Execute` | checks and nested run; waiting run unscheduled | `ReactionExecuted` | no |
| 37 | Reaction.cs | `Reaction.Pause()`, `Pause(Action)`, `Pause(Func)` | recording paused if a reaction was recording | `PauseChanged` (paused) only when a pause really starts | per pause |
| 38 | Reaction.cs | `PauseScope.Dispose`, the `finally` of `Pause(Action/Func)` | recording continues | `PauseChanged` (resumed) | per pause |
| 39 | Scheduler.cs | `Scheduler` constructor / `Install` | scheduler created and installed on its thread | `SchedulerCreated` | no |
| 40 | Scheduler.cs | `Scheduler.Shutdown` | shutdown requested | `SchedulerShutdown` (requested) | no |
| 41 | Scheduler.cs | `Scheduler.FinishShutdown` | queue cleared, reactors disposed, scheduler uninstalled | `SchedulerShutdown` (finished) | no |
| 42 | Scheduler.cs | `Scheduler.TryAddReactor`, prune branch | dead weak reactor handles removed | `WeakReactorCollected` per dead handle | no |
| 43 | Scheduler.cs | `Scheduler.Dequeue`, dead `WeakReaction` | queued run of a collected weak reactor skipped | `WeakReactorCollected` (if not reported yet) | no |
| 44 | Reactive.cs | `Reactive.OnUnhandledException` | exception without a caller (reaction or queued action) | `UnhandledException` | rare |
| 45 | Reactive.cs | `Reactive.Shutdown` | every scheduler shut down | covered by 40/41 per scheduler; `SessionEnd` optional | no |
| 46 | Schedulers of WPF, WinForms, Blazor | constructors | UI schedulers created | `SchedulerCreated` with kind | no |
| 47 | Computed reaction body | `Reactor.Computed` lambda | computed value written to its register | covered by `RegisterWritten` of that register; the reaction kind marks it | per run |

Computed values are ordinary reactions, so they need no hook of their own beyond marking the kind
at creation. The same holds for `When`.

### Timed triggers

`RunAfter`, `RunNotBefore`, `Trigger(ts)` and `Suspend` all end in `Scheduler.Requeue`. One hook there
sees the old and new timing and can classify the change: newly queued, moved earlier, moved later,
unchanged, unscheduled, timing only, ignored. The cause (which register, manual, self, dispose,
execute) is not known inside `Requeue`. It can be passed down by a thread-local "current cause" set
by the caller (`TriggerReactions` loop, `Reaction.Trigger`, `Dispose`, `Execute`), or the cause can be
left to the reader, which correlates `RegisterTriggered` with the `ReactionQueued` events that follow on
the same thread. Passing the cause is more reliable when several threads trigger at once.

## 3. Protocol

See `src/Fluorine.Monitoring/monitor.proto`. Summary:

- proto3, `package fluorine.monitor`, `option csharp_namespace = "Fluorine.Monitoring.Protocol"`.
- The stream is a sequence of length-delimited `Envelope` messages (varint length prefix), readable
  with `ParseDelimitedFrom` in every protobuf library.
- `Envelope`: `sequence`, `time_ns` since session start, `thread_id`, `scheduler_id`, and a `oneof event`.
- Session: `Hello` (protocol version, library version, platform, runtime, wall-clock start, session id,
  enabled categories), `SnapshotBegin` / `SnapshotEnd`, `EventsDropped`, `SessionEnd`.
- Schedulers: `SchedulerCreated`, `SchedulerTurnStarted`, `SchedulerTurnFinished`, `SchedulerShutdown`.
- Reactors: `ReactorCreated`, `ReactorDisposed`, `ReactorCleared`, `WeakReactorCollected`.
- Reactions: `ReactionCreated`, `ReactionQueued`, `ReactionStarted`, `ReactionFinished`,
  `ReactionDisposed`, `ReactionException`, `ReactionExecuted`.
- Registers and dependencies: `RegisterCreated`, `RegisterNamed`, `RegisterWritten`,
  `RegisterTriggered`, `ReadRecorded`, `DependencyAdded`, `DependencyRemoved`.
- Pause: `PauseChanged`. Actions and errors: `ActionQueued`, `ActionFinished`, `UnhandledException`.
- `ValueSnapshot` (type name, `ToString()` preview, null and truncated flags) is optional and only
  filled when value capture is on.
- Ids are 64-bit, assigned per process and session, never reused; 0 means none.
- Language-neutral: no C#-only types; the JS, Python and Java ports can emit the same stream.

Snapshot: when a monitor attaches to an application that is already running, the emitter first
sends `Hello`, `SnapshotBegin`, then `*Created` events with `snapshot = true` for the schedulers,
reactors, reactions and registers it can reach, plus `DependencyAdded` for existing dependencies,
then `SnapshotEnd`. Registers are only reachable through the dependencies of live reactions, so
registers that no reaction reads are not in the snapshot; they appear when first read or written
while monitoring. A reader treats a `*Created` for an unknown id outside the snapshot as a late
discovery.

## 4. Hook interface in the core (design, not implemented)

The core gets no new dependency. Protobuf lives only in `Fluorine.Monitoring`.

```csharp
namespace Fluorine;

public interface IReactiveMonitor
{
    // Bit mask of EventCategory: lets hot paths skip work (e.g. reads) the monitor does not want.
    ulong Categories { get; }

    void RegisterCreated(Register register, RegisterKind kind, Register owner, object key);
    void RegisterWritten<T>(Register<T> register, bool changed, T oldValue, T newValue);
    void RegisterTriggered(Register register, HashSet<Reaction> listeners);
    void ReadRecorded(Register register, Reaction reaction, bool newDependency);
    void DependencyRemoved(Register register, Reaction reaction, DependencyRemoval reason);

    void ReactionCreated(Reaction reaction, ReactionKind kind, Register computedRegister);
    void ReactionQueued(Reaction reaction, QueueCause cause, QueueChange change, Register source, Timing before, Timing after);
    void ReactionStarted(Reaction reaction, bool nested);
    void ReactionFinished(Reaction reaction, bool nested, long durationTicks, bool threw, int kept, int dropped);
    void ReactionDisposed(Reaction reaction);
    void ReactionException(Reaction reaction, Exception exception);
    void PauseChanged(Reaction reaction, bool paused);

    void ReactorCreated(Reactor reactor, Scheduler scheduler, bool keepAlive);
    void ReactorDisposed(Reactor reactor, bool fromShutdown);
    void ReactorCleared(Reactor reactor, int reactionsDisposed);
    void WeakReactorCollected(ulong reactorId, Scheduler scheduler);

    void SchedulerCreated(Scheduler scheduler);
    void SchedulerTurn(Scheduler scheduler, object item, bool started, long durationTicks);
    void SchedulerShutdown(Scheduler scheduler, bool finished);
    void UnhandledException(Reaction reaction, Exception exception);
}
```

The exact signatures can change during implementation; the point is that the core passes its own
objects and the monitor maps them to ids and protobuf messages. `Timing` is internal, so either the
hook takes the two `long` values or `Fluorine.Monitoring` gets `InternalsVisibleTo`.

Attachment:

```csharp
public static class Reactive
{
    static volatile IReactiveMonitor _monitor;
    public static IReactiveMonitor Monitor
    {
        get => _monitor;
        set => _monitor = value;
    }
}
```

Each hook is one read of a volatile static field and a null check:

```csharp
var m = Reactive.Monitor;
if (m != null) m.RegisterTriggered(this, _listeners);
```

When no monitor is attached this is a single load and a well-predicted branch, with no allocation.

### Ids

Two options:

1. **Lazy id field** on `Register`, `Reaction`, `Reactor` and `Scheduler`: 8 bytes per object, always,
   even when nobody monitors. Fastest lookup when monitoring.
2. **`ConditionalWeakTable`** in the monitoring assembly, from object to id: no cost in object size
   when monitoring is off, a lookup per event when on, and entries disappear with the object.

Recommendation: option 2 for registers, reactions and reactors, so unmonitored applications pay
nothing in memory. Weak reactors need their id kept after collection: store the reactor id on the
scheduler's `WeakReference<Reactor>` handle (a small subclass) or in a table keyed by the handle,
only while a monitor is attached.

Creation events: objects created before a monitor is attached have no creation event in the
stream; the snapshot covers the reachable ones.

### Threading

- Hooks run on whatever thread causes the event: writer threads, scheduler threads, UI threads,
  the thread pool for pooled schedulers. The monitor implementation must be thread-safe.
- Some hooks run under a lock (`TriggerReactions` holds the register lock, `Requeue` holds the
  scheduler lock). The monitor must not call back into Fluorine and must not block on I/O there.
- Design: the hook fills a small pooled event record and puts it in a lock-free or lightly locked
  queue; one writer thread assigns `sequence`, serializes and writes length-delimited messages to
  the stream. Sequence numbers are assigned by the writer thread, so they follow the order in which
  events were enqueued; events from different threads are ordered by enqueue time.
- If the queue grows past a limit (slow reader), events are dropped and an `EventsDropped` message
  reports how many, and the sequence gap shows it too. The application never blocks on the monitor.
- A monitor that throws must not break the application: the emitter catches and detaches itself.

### The Fluorine.Monitoring project

`src/Fluorine.Monitoring/Fluorine.Monitoring.csproj` targets the same frameworks as the core
(net48, net8.0 to net11.0), references `Fluorine`, `Google.Protobuf` 3.37.1 and `Grpc.Tools` 2.86.0
(build only), and compiles `monitor.proto`. It builds with 0 errors.

Planned content (not written yet):

- `StreamMonitor : IReactiveMonitor`: maps objects to ids, builds envelopes, queues them, and writes
  length-delimited messages to any `Stream`: a file, a TCP socket, a named pipe.
- Options: enabled categories, value capture on/off and preview length, queue limit, snapshot on attach.
- `ReactiveMonitor.Attach(stream, options)` / `Detach()` helpers.

## 5. Performance notes

- **Off:** one volatile load and branch per hook site. The hottest sites are `RecordRead` /
  `Subscribe` (every read inside a reaction), `Register<T>.Value` get and set, `TriggerReactions` and
  `Requeue`. Measure with the existing benchmarks in `perf/` before and after adding the hooks.
- **On:** every event costs id lookups, a record, an enqueue and later serialization. Reads are by
  far the most frequent event; `ReadRecorded` is therefore a separate category, off by default.
  `DependencyAdded` and `DependencyRemoved` are enough to follow the dependency graph.
- Equal writes (`changed = false`) can be frequent; off by default.
- Value snapshots call `ToString()` on user objects, which costs time and can run user code or
  throw; opt-in, length-limited, exceptions caught.
- Turn and run events take two timestamps per run; cheap compared with the run itself, but they can
  be switched off through the scheduler/runs categories.
- Stack traces in exception events are expensive; only on exceptions, which are rare.

## 6. Open questions for Werner

1. Transport: should the default be a file, a TCP port the application listens on, a TCP connection the application opens to a viewer, or a named pipe? Should several transports be supported from the start?
2. Value previews: do you want value snapshots (type name and `ToString()` preview) in the stream, and should they be opt-in?
3. Filtering: should the monitor support categories (reads, equal writes, turns) and filters by reactor, scheduler or name, and should sampling be possible for very busy applications?
4. Commands back: should the monitor channel also accept commands from the viewer (for example start/stop categories, request a snapshot, trigger or dispose a reaction), or stay one-way?
5. Other ports: should the JavaScript, Python and Java ports emit the same protocol later?
6. Viewer: do you plan a live viewer, and if so what should it show first (dependency graph, timeline of runs, reaction run counts)?
7. Names: should the source generator set `Register.Name` to the property name, so generated registers show readable names in the monitor?
8. Shadow registers: should the per-key and per-index watch registers of collections be reported, or hidden behind their collection?
9. Late attach: is a snapshot of the existing objects needed when monitoring starts in an already running application?
10. Packaging: should `Fluorine.Monitoring` become a separate NuGet package?
