# Monitoring a live Fluorine application

Status: implemented on branch `monitor` (C# only).

Fluorine exposes a zero-dependency hook interface (`IReactiveMonitor`) in the core library and a
separate NuGet package, `Fluorine.Monitoring`, that emits a length-delimited protobuf stream
(`fluorine.monitor`) over TCP or to a file. A console viewer (`Fluorine.Monitoring.Viewer`)
connects to a running application or reads a recorded file and prints the chronological event list.

## 1. Quick start

### One-line start in your application

Reference `Fluorine.Monitoring` and call one of:

```csharp
using Fluorine.Monitoring;

// Listen on TCP port 5999 (loopback) with a 10,000-event replay ring buffer:
using var monitor = FluorineMonitor.Start(port: 5999);

// Or write directly to a file:
using var fileMonitor = FluorineMonitor.StartFile("trace.pb");
```

Options are optional:

```csharp
using var monitor = FluorineMonitor.Start(5999, new MonitorOptions
{
    Categories = MonitorCategory.Default | MonitorCategory.Values | MonitorCategory.EqualWrites,
    MaxValuePreviewLength = 120,
    RingBufferCapacity = 10_000, // 0 disables the replay buffer
    QueueCapacity = 16_384,
});
```

Calling `FluorineMonitor.Stop()` (or disposing the returned handle) detaches `Reactive.Monitor`,
flushes pending events, writes `SessionEnd`, and closes the server or file.

### Optional environment-variable auto-start

On .NET 5+ (`net8.0`–`net11.0`), `Fluorine.Monitoring` includes a `[ModuleInitializer]` that reads
`FLUORINE_MONITOR` when the assembly is first loaded:

- `FLUORINE_MONITOR=tcp:5999` — starts the TCP server on port 5999
- `FLUORINE_MONITOR=file:/path/to/trace.pb` — writes to the given file

**Important:** a module initializer only runs once the CLR actually loads `Fluorine.Monitoring.dll`
(for example when code first references a type in it). Calling `FluorineMonitor.Start(...)` or
`FluorineMonitor.StartFile(...)` explicitly at application startup is the reliable way. On `net48`,
`[ModuleInitializer]` is not available, so use the explicit call.

### Running the console viewer

```bash
# Connect to the default 127.0.0.1:5999
dotnet run --project src/Fluorine.Monitoring.Viewer

# Connect to a specific host and port
dotnet run --project src/Fluorine.Monitoring.Viewer -- 127.0.0.1:5999

# Read a recorded file
dotnet run --project src/Fluorine.Monitoring.Viewer -- --file trace.pb
```

While connected over TCP, you can type commands at stdin:

- `trigger reaction <id>` — manually triggers the reaction via `Reaction.Trigger()`
- `trigger register <id>` — manually triggers the register via `Register.TriggerReactions()`
- `quit` — disconnect and exit

The viewer prints one line per event with sequence number, timestamp since session start, thread
id, scheduler, event kind, and ids resolved to names from earlier `*Created` / `RegisterNamed`
events. If older creation events were evicted from the ring buffer before the viewer connected, the
viewer tolerates unknown ids and prints them as `#<id>`.

## 2. Design decisions

- **Scheduler identity without subclass changes:** monitoring is entirely in the base `Scheduler`.
  Subclasses, including WPF, WinForms, Blazor and user-defined schedulers, need no monitoring code.
  `SchedulerCreated` carries `type_name` (`GetType().Name`) and `name`.
  The name comes from the scheduler's public `Name` property if it has one, otherwise from its
  thread's name. Subclasses set their names after the base constructor returns, so the protobuf
  monitor emits `SchedulerCreated` lazily, immediately before the first event in that monitoring
  session that refers to the scheduler. This also reports schedulers created before monitoring started.

1. **Transport:** `StreamMonitor` writes length-delimited `Envelope` protobuf messages to any
   `Stream` (files, memory streams, pipes). `TcpMonitorServer` listens on a TCP port (default
   `127.0.0.1:5999`) and serves multiple viewers concurrently.
2. **Value previews:** opt-in via `MonitorCategory.Values`. Each `ValueSnapshot` records the type
   name and a truncated `ToString()` preview (exceptions from `ToString()` are caught).
3. **Categories (no sampling):** `MonitorCategory.Default` enables lifecycle, changed writes and
   triggers, queue transitions, runs, dependencies, pause, and scheduler reaction turns.
   `Reads` (every recorded read including repeats), `EqualWrites` (no-op writes where the new value
   equalled the old value), and `Values` are off by default.
4. **Queued actions are not monitored:** `Scheduler.Queue(Action)` helpers do not emit queue or
   turn events. Unhandled exceptions from queued actions still appear via `UnhandledException`.
5. **Minimal commands back:** over the same TCP connection, a viewer can send length-delimited
   `Command` messages (`TriggerReactionCommand`, `TriggerRegisterCommand`). The monitor resolves
   ids through `WeakReference` lookups, executes `Reaction.Trigger()` or
   `Register.TriggerReactions()` on a thread-pool work item (never on the reader thread while
   holding monitor locks), and replies with a `CommandResult` envelope.
6. **Ring buffer instead of late-attach snapshot:** while started, the monitor keeps an in-memory
   ring buffer of recent already-encoded protobuf events (default 10,000; set
   `RingBufferCapacity = 0` to disable). When a TCP viewer connects, the server atomically
   snapshots the ring buffer and registers the live sink, sends `Hello`, replays the buffered
   events framed by `ReplayBegin` and `ReplayEnd` (keeping original sequence numbers and
   timestamps so gaps are visible), and then streams live events. Because `*Created` / `RegisterNamed`
   events older than the buffer may have been evicted, viewers must tolerate unknown ids.
7. **Hard GC guarantee:** the monitor, its writer queue, and its ring buffer **never** hold strong
   references to registers, reactions, reactors, schedulers, user values, delegates, or exceptions.
   - Object → id uses `ConditionalWeakTable<object, IdBox>` only.
   - Weak reactors store their id against the scheduler's `WeakReference<Reactor>` handle so
     `WeakReactorCollected` still reports the id after collection.
   - Trigger command id → object lookups use `WeakReference<Reaction>` / `WeakReference<Register>`.
   - Values and exceptions are converted to strings at hook time, and the ring buffer stores only
     already-encoded delimited `byte[]` payloads.
8. **Source generator naming:** `ReactivePropertyGenerator` sets `Register.Name` to the property
   name on every generated backing register (`new global::Fluorine.Register<T>() { Name = "Prop" }`).
9. **Collection shadow registers:** internal per-key, per-index, and per-end (`head`/`tail`) watch
   registers are reported with `RegisterKind.Shadow`, `owner_register_id`, and `key`.
10. **C# first, separate NuGet package:** `Fluorine.Monitoring` is a packable project targeting
    `net48` and `net8.0`–`net11.0`, while `Fluorine` core stays dependency-free.

## 3. Core hook architecture

`Reactive.Monitor` is a `volatile IReactiveMonitor` static field on `Reactive`. Every hook site in
the core checks `var m = Reactive.Monitor; if (m != null)` before calling into `MonitorHooks`:

- **When monitoring is off:** one volatile read and a predicted-not-taken branch per hook site; zero
  allocations and no thread-local cause writes.
- **Safety:** `MonitorHooks` checks `m.Categories` and wraps every call in `try / catch`. If a
  monitor throws, `Reactive.OnMonitorException(m)` detaches it automatically so it can never break
  the application.
- **Queue cause tracking:** all triggers and timing changes (`Trigger`, `RunAfter`, `RunNotBefore`,
  `Suspend`, `Dispose`, `Execute`) flow through `Scheduler.Requeue`. When monitoring is active,
  callers set a lightweight `[ThreadStatic]` cause scope so `Requeue` knows whether a register,
  initial add, manual trigger, self timer, dispose, or inline execute caused the change.

## 4. Hook points

| # | File | Method | What happens | Monitor event(s) | Hot |
|---|------|--------|--------------|------------------|-----|
| 1 | Register.cs | `Register()` | signal, collection, or custom register created | `RegisterCreated` | no |
| 2 | Register.cs | `Register<T>(T)` | value register created with initial value | `RegisterCreated` (optional initial snapshot) | no |
| 3 | Unregister.cs, ReactiveQueue.cs | `Unregister`, `Unregister<K>`, `ShadowRegister` | collection per-key/index/end watch register created | `RegisterCreated` (kind shadow, owner, key) | no |
| 4 | Register.cs | `Register.Name` setter | register named (also by `[Reactive]` generator) | `RegisterNamed` | no |
| 5 | Reaction.cs | `Reaction.Subscribe` | read recorded (existing or new dependency) | `ReadRecorded` (`Reads` category), `DependencyAdded` | **yes** |
| 6 | Reaction.cs | `Reaction.UnsubscribeStale` | stale, disposed, or shutdown dependencies dropped | `DependencyRemoved`, counts in `ReactionFinished` | per run |
| 7 | Unregister.cs | `Unregister.RemoveListener` | shadow register loses last listener | `DependencyRemoved` (unlistened) | no |
| 8 | Register.cs | `Register<T>.Write` / `StoredValue` | value written (changed or equal) | `RegisterWritten` (equal writes behind `EqualWrites`) | **yes** |
| 9 | Register.cs | `Register.TriggerReactions` | register notifies all listeners | `RegisterTriggered` + cause scope | **yes** |
| 10 | Reactor.cs | `Reactor(Scheduler, bool)` | reactor created | `ReactorCreated` | no |
| 11 | Reactor.cs, AutoNotify.cs | `Add`, `Computed`, `When`, `AddReactiveMethods`, `AutoNotify.Arm` | reaction created and first run queued | `ReactionCreated` (with kind), `ReactionQueued` (initial) | no |
| 12 | Reactor.cs | `Dispose` / `DisposeFromShutdown` / `Clear` | reactor disposed or cleared | `ReactorDisposed`, `ReactorCleared` | no |
| 13 | Reaction.cs | `Trigger`, `Suspend`, `RunAfter`, `RunNotBefore`, `Dispose` | timing / disposal requested | `ReactionDisposed`, cause scope for `ReactionQueued` | per trigger |
| 14 | Scheduler.cs | `Scheduler.Requeue` | heap push, move, unschedule, timing-only, ignored | `ReactionQueued` | **yes** |
| 15 | Scheduler.cs | `Scheduler.RunObject` (reactions only) | scheduler runs one reaction turn | `SchedulerTurnStarted` / `SchedulerTurnFinished` | per run |
| 16 | Reaction.cs | `Reaction.Run`, `Reaction.NestedRun` | reaction run lifecycle and exceptions | `ReactionStarted`, `ReactionException`, `ReactionFinished` | per run |
| 17 | Scheduler.cs | `Scheduler.Execute` | inline execution | `ReactionExecuted` | no |
| 18 | Reaction.cs | `Pause`, `PauseScope.Dispose` | recording paused / resumed | `PauseChanged` | per pause |
| 19 | Scheduler.cs | first monitored occurrence, `Shutdown`, `FinishShutdown` | scheduler lifecycle | `SchedulerCreated`, `SchedulerShutdown` | no |
| 20 | Scheduler.cs | `TryAddReactor` weak prune | collected `keepAlive: false` reactors pruned | `WeakReactorCollected` | no |
| 21 | Reactive.cs | `OnUnhandledException` | unhandled exception from reaction or action | `UnhandledException` | rare |

## 5. Protocol (`src/Fluorine.Monitoring/monitor.proto`)

- `proto3`, `package fluorine.monitor`, `csharp_namespace = "Fluorine.Monitoring.Protocol"`.
- Length-delimited `Envelope` messages (`WriteDelimitedTo` / `ParseDelimitedFrom`).
- Reserved field numbers: `11, 12` (removed late-attach snapshot), `70, 71` (removed queued action events). In `SchedulerCreated`, field 2 and name `kind` are reserved; the scheduler type is sent as `type_name` (field 7).
- Session & framing: `Hello`, `ReplayBegin`, `ReplayEnd`, `EventsDropped`, `SessionEnd`.
- Commands (TCP viewer → app): `Command` (`TriggerReactionCommand`, `TriggerRegisterCommand`) and `CommandResult` reply envelope.

## 6. Testing

`tests/Fluorine.Monitoring.Tests` includes `RecordingMonitor` (backed by the same encoded-byte
ring buffer) and tests covering:

- Full in-memory stream round-trip and strictly increasing sequence numbers
- Default category filtering vs opt-in `Reads`, `EqualWrites`, and `Values`
- Disabled monitor (`Reactive.Monitor == null`) and automatic detach on monitor exceptions
- Collection shadow registers (`ReactiveHashedDictionary`, `ReactiveQueue`)
- `Pause`, `Computed`, `When`, `Execute`, `RunAfter`, `RunNotBefore`, and exceptions
- Queued actions not emitting turn events
- TCP ring-buffer replay on connect, eviction with preserved sequence numbers, live streaming, and
  manual `TriggerReaction` / `TriggerRegister` commands (valid + unknown ids)
- Hard GC test asserting that `Register`, `Reaction`, and weak `Reactor` are collected while
  their events remain in the ring buffer
- File transport round-trip and `ReactivePropertyGenerator` `Register.Name` output
