# Fluorine: reference for LLM coding agents

Fluorine is a reactive programming library for C#. State lives in registers. Code that must stay in step with that state is a reaction. A reaction declares no dependencies: every register it reads while it runs becomes a dependency, and a change to one of them queues another run on the reaction's event loop. Dependencies are rediscovered on every run.

Fluorine is not Rx, `INotifyPropertyChanged` or MobX: there is no `Subscribe`, no change event on a register, no operator chain, and no synchronous propagation.

| Package (assembly) | Contents | Target frameworks |
|---|---|---|
| `Fluorine` | registers, reactors, reactions, `Scheduler`, `ThreadScheduler`, `Reactive`, reactive collections, `AutoNotify` | net48, net8.0, net9.0, net10.0, net11.0 |
| `Fluorine.Wpf` | `DispatcherScheduler`, `ObservableCollectionConverter`, `DictionaryViewMode` | net48, net8.0-windows, net9.0-windows, net10.0-windows, net11.0-windows |
| `Fluorine.WinForms` | `WinFormsScheduler`, `FormsReactor`, `TextConverter<T>`, `TextConverters` | net48, net8.0-windows, net9.0-windows, net10.0-windows, net11.0-windows |

Version 0.9.0. Every type is in the namespace `Fluorine`; XAML uses `xmlns:fluorine="clr-namespace:Fluorine;assembly=Fluorine.Wpf"`. Source, topic pages and issues: github.com/flintvane/fluorine.

**Rule IDs.** Every rule is identified as `R-<AREA>-<n>` (for example `R-READ-3`). IDs are stable: a rule keeps its ID, a retired rule leaves its number unused, and a new rule takes the next free number in its area. Areas: `REG` registers, `SIG` signals, `READ` reads and dependencies, `TRIG` writes, triggers and ordering, `RXN` reactors and reactions, `SCHED` schedulers and shutdown, `EXC` exceptions and logging, `COMP` computed values, `COL` all collections, `CREATE` creating collections, `SET`, `DICT`, `MDICT`, `ARR`, `LIST`, `QUEUE`, `AN` AutoNotify, `RM` reactive methods and the generator, `WPF`, `FORMS`, `TIME` timed runs.

## 1. Mental model

1. Reading a `Register<T>`'s `Value` inside a running reaction subscribes that reaction. Writing a value that is not `object.Equals` to the stored one stores it, then triggers the subscribed reactions.
2. Triggering queues a run on the reaction's scheduler and returns; a reaction never runs inline, except through `Reaction.Execute()` (R-RXN-12). Runs coalesce: a reaction sees the latest state, not every intermediate value.
3. A `Reactor` creates and owns reactions (`reactor.Add(() => ...)`) and is bound to one `Scheduler`, an event loop on one thread. Disposing the reactor disposes its reactions.
4. Registers can be read and written from any thread; reactions run only on their scheduler's thread.
5. Collections publish immutable pictures (versions). `newer.Diff(older)` lists the net changes; `target.Apply(changes)` replays them.
6. `Reactive.Shutdown()` stops every scheduler, disposes the reactors that are still alive and waits until all have finished. Work that is still queued does not run, so finish what must happen first, for example with `scheduler.Run(() => { })` (R-SCHED-12). Call it at the end of the program.

## 2. Type chooser

| Job | Type | Create | A read records |
|---|---|---|---|
| One value | `Register<T>` | `new Register<T>()`, `new Register<T>(initial)` | `Value` getter: that register |
| Signal with no value | `Register` | `new Register()` | `RecordRead()`; fire with `TriggerReactions()` |
| Set | `ReactiveSet<T>` | `ReactiveSet<T>.Create(...)`; `Create(IComparer<T>)` to order by a key | `Contains(x)`: presence of x. `Values`, `Count`, enumeration: whole set |
| Dictionary | `ReactiveDictionary<TKey,TValue>` | `ReactiveDictionary<TKey,TValue>.Create(...)`; `Create(IComparer<TKey>)` to order by key | `ContainsKey`: presence. `TryGetValue`, indexer: that key's value. `Entries`, `Keys`, `Values`, `Count`, enumeration: whole |
| Set of values per key | `ReactiveMultiDictionary<TKey,TValue>` | `ReactiveMultiDictionary<TKey,TValue>.Create(...)` | `ContainsKey`: presence. `TryGetValues`, `Contains(k,v)`: the whole group of k. `Entries`, `Keys`, `Count`, `KeyCount`, enumeration: whole |
| Fixed-length slots | `ReactiveArray<T>` | `new ReactiveArray<T>(length)` or `(IEnumerable<T>)` | indexer: that slot. `Value`, `Count`, `Length`, enumeration: whole |
| Sequence | `ReactiveList<T>` | `new ReactiveList<T>()` or `(IEnumerable<T>)` | indexer: that position. `Contains(x)`: whether x occurs. `Value`, `Count`, `IndexOf`, enumeration: whole |
| Queue of work items, FIFO by default, LIFO with `PopBack` | `ReactiveQueue<T>` | `new ReactiveQueue<T>()` or `(IEnumerable<T>)` | `PopFront`, `TryPopFront`: whether a new head is available; `PopBack`, `TryPopBack`: the same at the tail; `Count`: the number of elements |
| Derived value | `reactor.Computed(register, func)` | register is yours | (the function's reads) |
| WPF `INotifyPropertyChanged` | `AutoNotify` | derive; stored properties are `[Reactive] public partial T Name { get; set; }` (generator `Fluorine.Generators.dll`, R-RM-4); derived values are getters marked `[AutoNotify]` | (the getters' reads) |
| Text, visibility, enabled in WinForms | `FormsReactor` | `new FormsReactor()` | (the read functions' reads) |

## 3. Core rules

### 3.1 Registers

- **R-REG-1** `Register` is a register without a value that remembers which reactions read it. `Register<T>` derives from it and adds a typed value and equality. Both can be derived from.
- **R-REG-2** `new Register<T>()` holds `default(T)`. `new Register<T>(initial)` stores `initial` without triggering. Constructors and `Value` work from any thread.
- **R-REG-3** The `Value` getter records a read, then returns the stored value. The setter performs a write.
- **R-REG-4** Equality is `object.Equals(value, stored)`. A class needs an `Equals(object)` override to compare by value; `IEquatable<T>` alone is not consulted. Records, strings and enums compare by value.
- **R-REG-5** A write of an unequal value stores it, then triggers the subscribed reactions. A write of an equal value stores nothing and triggers nothing.
- **R-REG-6** Mutating a stored object in place is not a write and triggers nothing. Store immutable values, replace the object, or call `TriggerReactions()`.
- **R-REG-7** `Equals` is user code and runs outside the register's lock. An exception from it reaches the writer; nothing is stored or triggered.
- **R-REG-8** `bool SetValue(T)` writes like the setter and returns true when the value changed. `bool SetValue(T, out T old)` also yields the previous value, also when it returns false, and records no read: `old` serves to release the old value, not for control flow.
- **R-REG-9** `Register.Name`, `Reactor.Name` and `Reaction.Name` are settable and serve logs and debugging. A reaction's name starts as the name passed to `Add`.
- **R-REG-10** A class derived from `Register<T>` reads and writes its backing value through the protected `StoredValue`, which records no read and triggers nothing.

### 3.2 Signals and shadow registers

- **R-SIG-1** A `Register` without a value is a pure signal. `RecordRead()` subscribes the running reaction (it does nothing when no reaction is recording). `TriggerReactions()` triggers every connected reaction. Both work from any thread.
- **R-SIG-2** `TriggerReactions()` on any register, also a `Register<T>`, triggers its readers regardless of equality and leaves the value unchanged.
- **R-SIG-3** Shadow register: a control that holds its own data sits next to a signal. The control's change event calls `TriggerReactions()`; the accessor calls `RecordRead()` and then returns the control's value, so readers of the accessor are notified when the control changes.

### 3.3 Reads and dependencies

- **R-READ-1** A read is recorded when a reaction is running on the reading thread and recording is not paused. Code on another thread never subscribes the calling reaction; if that thread runs a reaction, its reads belong to that one.
- **R-READ-2** Reads in event handlers, in continuations after an `await`, on other threads and outside any reaction record nothing. The same lambda can run as an ordinary call, where nothing is recorded.
- **R-READ-3** A read subscribes before the value is returned; a write stores before it triggers. A write between subscribe and return still triggers the reader, and a triggered reaction that re-reads sees the new value or a newer one.
- **R-READ-4** After each run, registers read in the previous run but not in this one are unsubscribed. A branch not taken creates no dependency; taking it again subscribes again.
- **R-READ-5** `Reaction.Pause()` pauses recording and returns a `Reaction.PauseScope`, a struct implementing `IDisposable` that continues recording when disposed. Disposing a scope does nothing when no reaction was running, or the running reaction was already paused, when `Pause()` returned it, so `using (Reaction.Pause())` works in both cases; disposing a scope more than once has no further effect. `Reaction.Pause(Action)` and `Reaction.Pause<T>(Func<T>)` pause, run the delegate and continue in a `finally`, also when the delegate throws. Pauses nest. Use them around code that reads registers which are not dependencies, such as layout triggered by assigning a control.
- **R-READ-6** A paused read neither subscribes nor keeps a subscription alive. A register read both normally and paused in one run stays subscribed; one read only inside a pause is unsubscribed after the run. Writes inside a pause still trigger.
- **R-READ-7** Pausing is scoped through `Reaction.Pause`; there are no separate `PauseRecording` or `ContinueRecording` methods. A pause belongs to the running reaction; outside a running reaction pausing has no effect, and `Pause(Action)` and `Pause<T>(Func<T>)` simply call the delegate. A pause that is not ended ends with the running reaction, so a `PauseScope` that is never disposed never leaves a later reaction paused.
- **R-READ-8** `Reaction.Current` returns the reaction running on this thread, paused or not, or null. `Reaction.IsRecording` is true when a reaction runs here and is not paused.
- **R-READ-9** A reaction is a synchronous run. An `async` lambda runs up to the first `await` that suspends, and those reads are recorded. Code after it is ordinary code: it records nothing, its exceptions are not handled by the reaction, `Reaction.Current` is null, and an exception in an `async void` lambda goes to the synchronization context and can crash the application. When the awaited task is already complete, the continuation runs inside the run, so recorded reads can vary. Read every register before the first `await`.

### 3.4 Writes, triggers and ordering

- **R-TRIG-1** A trigger queues a run on the reaction's scheduler and returns. A reaction never runs inline, also not when the writer is on the scheduler's thread, except through `Reaction.Execute()` (R-RXN-12). Triggering and queueing (`Reaction.Trigger()` included) raise nothing of their own; a refused run (during shutdown) is silent, and `Trigger()` on a disposed reaction does nothing.
- **R-TRIG-2** A reaction is queued at most once. Triggers before its run starts coalesce into one run. A trigger during a run queues one further run.
- **R-TRIG-3** After the last modification of a register, every reaction that read it runs at least once, unless its loop is shutting down. Intermediate values can be skipped; no mode delivers every value. Use `ReactiveQueue<T>` for items that must each be handled.
- **R-TRIG-4** A scheduler runs queued reactions first come first served, one at a time, with no priorities, and gives other work of its loop, such as UI messages, its turn.
- **R-TRIG-5** A reaction that writes a register it reads triggers itself, and its next run goes to the end of the queue. There is no cycle detection: reactions that never reach a fixpoint keep running. An equal write ends a chain.
- **R-TRIG-6** Writes take effect immediately, with no transaction and no local copy; a reaction sees its own writes at once. Writes to several registers on one loop are seen together by reactions on that loop, because none can run in between. Across threads a reaction can see some writes and not others; there is no atomic multi-register write.
- **R-TRIG-7** A reaction can observe registers from different moments (glitches) and must tolerate inconsistent combinations. State that must be consistent as a whole is one immutable value in one register, replaced as a whole. A derived value, a reaction that writes a register, is correct after its scheduler turn.
- **R-TRIG-8** Same loop: a reaction created on its creator's own loop starts after the creator's current run finishes, so create all reactions, write the variables, and nothing runs in between. Other loop: the reaction can run before the creator finishes.
- **R-TRIG-9** Reactions on different schedulers run in parallel. A writer never waits for a reaction, and no reaction or `Equals` runs under a lock.

### 3.5 Reactors and reactions

- **R-RXN-1** `Reactor.Add(Action lambda)` and `Add(string name, Action lambda)` create a reaction, queue its first run on the reactor's scheduler and return the `Reaction`. It runs once at creation and again after any register it read changed. Reactions are created only through a reactor.
- **R-RXN-2** A reaction belongs to exactly one reactor and runs on that reactor's scheduler for its whole life. Reactions that need different schedulers belong to different reactors.
- **R-RXN-3** `new Reactor()` uses `Scheduler.Current`, captured at creation. `new Reactor(Scheduler)` uses the given scheduler. When that scheduler, or `Scheduler.Current`, is null, the reactor uses `Scheduler.Default` (null until set). It throws `ReactiveException` only when both are null. Those two keep the reactor alive. `new Reactor(bool keepAlive)` and `new Reactor(Scheduler, bool keepAlive)` do the same and choose whether the scheduler keeps it alive. With `keepAlive: false` the scheduler holds the reactor weakly (R-RXN-9).
- **R-RXN-4** The lambda is fixed at creation; a null lambda acts as an empty one.
- **R-RXN-5** `Reactor.Dispose()` disposes every reaction; `Reaction.Dispose()` removes the reaction from its reactor; `Reactor.Clear()` disposes every reaction and keeps the reactor usable. Disposal works from any thread, from inside the reaction itself, and twice.
- **R-RXN-6** After disposal a queued run that has not started does nothing, later triggers have no effect, a run in progress completes without causing another run or creating subscriptions, and all subscriptions are removed.
- **R-RXN-7** `Add` and `Computed` on a disposed reactor create nothing and return null, without an error or a log entry. A reactor created on a scheduler that has started or finished its shutdown behaves as disposed. Check for null where a shutdown can overlap.
- **R-RXN-8** `Reactor.Queue(Action)` queues the action on the reactor's scheduler (R-SCHED-7) and drops it silently on a disposed reactor. Delayed queueing: R-TIME-10.
- **R-RXN-9** Whether the scheduler keeps a reactor alive is fixed at creation (R-RXN-3). `Reactor()` and `Reactor(Scheduler)` hold the reactor strongly until `Dispose` or the scheduler's shutdown, so dropping the last user reference frees nothing: the reactor stays in memory, with its reactions and the registers they read, until then. `Reactor(bool keepAlive)` and `Reactor(Scheduler, bool keepAlive)` take the choice: with `keepAlive: false` the scheduler holds it weakly, and the reactor lives only through its owner and the registers its reactions read, and it can be collected without being disposed. Queued runs of its reactions, immediate or timed, do not keep it alive; if the reactor is collected before a queued run starts, that run does not happen. `Dispose` is how to stop a reaction early. Shutdown disposes the reactors still alive.
- **R-RXN-10** A reaction can create reactions. They are ordinary: owned by the reactor they are added to, no parent-child ownership, no automatic disposal, each queued. Creating objects with their own reactions on every run, and reading from them, creates and triggers new reactions forever; create such objects once and reuse them.
- **R-RXN-12** `Reaction.Execute()` runs the reaction at once, inline on the caller's stack, on the scheduler of the reaction, and returns when the run has ended. It runs only on the logical thread of that scheduler (for a thread, WPF or WinForms scheduler that thread; for a pooled scheduler, the thread while it runs one of its items) and only when no reaction is recording: no reaction runs on the thread, or the running reaction is paused. Otherwise it throws `ReactiveException` and the reaction does not run. Once the shutdown of the scheduler has begun it does nothing and throws nothing; on a disposed reaction it runs nothing. The inline run is an ordinary run: reads are recorded, writes trigger, an exception of the lambda is logged and does not reach the caller. A paused outer reaction is set aside with its pause state and continues as before afterwards; the inline run starts unpaused. During it `Scheduler.Current` is the reaction's scheduler and `Reaction.Current` the executed reaction; afterwards both are as before the call.
- **R-RXN-13** When `Execute` runs a reaction that is already running further out, directly or through other reactions executed inline, the nested run is merged into the reaction's outermost run: its reads count as reads of the outermost run, and a trigger during it queues another run after the outermost run. When a reaction executes a different reaction, each keeps its own reads. The lambda runs once per call, so its side effects happen each time.
- **R-RXN-14** An inline run does not wait for the queue and may run before reactions that are waiting. It replaces a waiting run of the same reaction: a run already waiting is skipped when its turn comes. A trigger after the inline run queues one new run; further triggers before that run starts are coalesced with it.
- **R-RXN-15** `Reactor.When(Func<bool> func, Action a)` waits until `func` returns true, then runs `a` once and discards the waiting reaction. It adds one reaction, like `Add`; the first check is queued on the reactor's scheduler and never runs inline, so even a condition that already holds runs `a` on a later turn. While `func` returns false, the registers it read stay dependencies and a later change checks again; dependencies follow the reads of each check. Once `func` returns true, the waiting reaction is disposed before `a` runs, so later changes run neither `func` nor `a` again. `a` runs with recording paused, so its reads do not subscribe; a null `a` runs nothing. `When` returns void. The waiting reaction belongs to the reactor, so `Dispose` or `Clear` on the reactor cancels a wait that has not fired. On a disposed reactor, or once its scheduler is shutting down, nothing is created. An exception from `func` is reported like any reaction exception and the wait continues; an exception from `a` is reported the same way, and the waiting reaction is already discarded.

### 3.6 Schedulers and shutdown

- **R-SCHED-1** A `Scheduler` runs reactions and queued actions one at a time; it is an event loop on one thread, or, for `PooledScheduler`, on the .NET thread pool (R-SCHED-14). Schedulers are created explicitly, live as long as the application, serve many reactors, and never block or starve each other. Any reactor can be given any scheduler.
- **R-SCHED-2** A thread has at most one scheduler, of any type, and it is the same object for the thread's life. `Scheduler.Current` is the scheduler of the calling thread, or null. `Scheduler.ForThread(Thread)` returns the scheduler of that thread, or null when it has none or has shut down. `Scheduler.Default` is the scheduler a reactor uses when the scheduler given to it, or `Scheduler.Current`, is null; it is null until set, for example to the application scheduler in Blazor, where component code runs outside the scheduler's items and `Scheduler.Current` is null (R-RXN-3).
- **R-SCHED-3** `CreateNew(string name)` on `ThreadScheduler` and `WinFormsScheduler`, and `DispatcherScheduler.CreateNew(string name, ApartmentState? sta = null)`, create a thread named `name` with a scheduler and a running loop, and return the scheduler once it is installed on the new thread; the loop keeps running. A null or empty name throws `ArgumentException` and creates no thread. The dispatcher thread is a single-threaded apartment thread only when `sta` asks for it (windows need `ApartmentState.STA`); the WinForms thread always is. `CreateNew(string name, Action action)` on each of the three is `CreateNew(name)` followed by `Run(action)` (R-SCHED-12): an exception of the action reaches the caller of `CreateNew`, is not logged, and the scheduler stays running. If the platform cannot bring up the thread or loop, its exception reaches the caller unchanged and unlogged, and no scheduler remains.
- **R-SCHED-4** `DispatcherScheduler.AttachToCurrent()` attaches to the dispatcher of the calling thread; `WinFormsScheduler.AttachToCurrent()` to the WinForms `SynchronizationContext` of the calling thread, and throws `ReactiveException` when there is none. A scheduler of the same type already attached is returned. Attaching a scheduler of another type to a thread that has one, or constructing a second scheduler on it, throws `ReactiveException`.
- **R-SCHED-5** The WinForms context exists once the message loop has started. `Application.Run(new Form())` constructs the form first, so attach and bind in `OnLoad`, not in a control constructor.
- **R-SCHED-6** Nested message pumps, such as a modal dialog (`ShowDialog`), `Application.DoEvents` or `Dispatcher.PushFrame`, are outside the specification and not a supported way of using Fluorine: a pump runs other code in the middle of a reaction, so the writes of the reaction are no longer processed as one and reads by that other code can be attributed to it. At most one reaction runs per thread, except an inline run inside a paused reaction (R-RXN-12); starting a reaction while another one records on the thread throws `ReactiveException`, and the second reaction does not start. To show a dialog from a reaction, call `reactor.Queue(() => ...)`.
- **R-SCHED-7** `Scheduler.Queue(Action)` and `Reactor.Queue(Action)` run the action on the loop in order with the reactions. The action is not a reaction and records no reads. They never run it inline, never block and raise nothing of their own. An exception from the action goes to `Reactive.UnhandledException`. Work still queued when a shutdown is requested does not run, including work waiting for a delay (R-TIME-11); work arriving later is ignored silently (R-SCHED-8).
- **R-SCHED-8** `Scheduler.Shutdown()` is a request: it returns at once without waiting, from any thread, also from inside a reaction (paused or not), which is then the last one the scheduler runs. From the request on: (1) queued reactions and actions no longer run, (2) the item running at that moment finishes, (3) new work and new reactors are refused silently, (4) the reactors that are still alive are disposed, disconnecting their reactions, and the scheduler is removed from its thread; that is the finish. The cleanup runs on the scheduler's own thread once the running item has returned, also for a scheduler attached to a UI loop. A second call starts nothing new. There is no per-scheduler wait; `Reactive.Shutdown()` waits (R-SCHED-9).
- **R-SCHED-9** `Reactive.Shutdown()` requests the shutdown of every scheduler, without waiting between them, then waits until all have finished, except the scheduler of the calling thread, which it does not wait for. It can be called from inside a reaction. The rules of `Scheduler.Shutdown()` apply to each scheduler. Schedulers announce themselves to `Reactive`; a finished scheduler leaves its list.
- **R-SCHED-10** After a shutdown has finished: `Scheduler.Current` is null on that thread (it stays installed until then, because the running item still runs on it); work offered to the scheduler is dropped silently; a reactor created on it behaves as disposed; a reaction whose first run was refused never runs. The scheduler ends a loop it created (a `ThreadScheduler` thread ends; `CreateNew` of a dispatcher or WinForms scheduler ends its loop) and leaves an attached loop running for the application to end.
- **R-SCHED-11** Writing your own scheduler: derive from `Scheduler`, construct it on the thread it owns (the protected constructor installs it there), and let the base class keep the queue, which holds delayed and suspended items too, so a custom scheduler honours timed runs. Override `protected virtual void OnQueueModified()` (called under `lock (this)` when the queue changes) to wake or post the loop. In the loop, under `lock (this)`, take due items with `protected object Dequeue(long now, out long nextDue)`, which returns the earliest due item (a `Reaction` or an `Action`) or null, with `nextDue` the due time of the earliest item or `long.MaxValue` when empty; `QueueEmpty` and `HasQueued(out long due)` inspect the queue. Run each item through `protected void RunObject(object)` on that thread, outside the lock (a reaction with its reads recorded, an action with its exception logged, null ignored). Shutdown: `Shutdown()` is not virtual; the first call marks the shutdown as requested and calls `protected abstract void InitiateShutdown()` once, under `lock (this)`, on the thread that made the request, and a later call does nothing. Override `InitiateShutdown()` to wake or post the loop (it may run on any thread and holds the lock, so it only signals or posts and never waits). The loop takes no queued item once `IsFinishing` and calls `protected virtual FinishShutdown()` on the owner thread after the running item has returned (it empties the queue, disposes the reactors, removes the scheduler from its thread and sets `_finished`). Helpers: `IsCurrentScheduler` (true when the caller runs this scheduler's work), `QueueClear()` (called by `FinishShutdown()` to empty the queue), `Scheduler.ValidateSchedulerName(string)`. `ThreadScheduler` is the compact example.
- **R-SCHED-12** `Scheduler.Run(Action)` runs the action on the scheduler and returns when it has run: inline on the scheduler's own thread, otherwise queued in order with the other work and awaited. The action is not a reaction and records no reads. An exception of the action is thrown again in the caller and not logged. If the scheduler finishes before the action ran, `Run` throws `ReactiveException`. A null action does nothing. `Scheduler.Run<T>(Func<T>)` returns the function's result; a null function returns `default(T)`. `scheduler.Run(() => { })` returns once all work queued before it has run.
- **R-SCHED-13** Queued work does not survive a shutdown request. Do the work that must happen before `Shutdown()` or `Reactive.Shutdown()`: use `Run` to wait for it, as in `io.Run(() => File.WriteAllText(path, text)); io.Shutdown();`. Create objects on a loop thread with `var model = scheduler.Run(() => new Model())`.
- **R-SCHED-14** `PooledScheduler.CreateNew(string name)` creates a scheduler without a thread of its own: it runs its items one at a time on the .NET thread pool, and consecutive items may run on different pool threads. It follows every scheduler rule (R-SCHED-1 to R-SCHED-13). While one of its items runs, it is `Scheduler.Current` of that thread, so `Reactor()` there uses it. Between items, a pool thread has no scheduler through it. At most one pooled scheduler exists at a time: a second `CreateNew` before the first has finished its shutdown throws `ReactiveException`; afterwards a new one can be created. A null or empty name throws `ArgumentException`. `Name` (get) is the name given to `CreateNew`; `ToString()` returns it. An item that blocks, for example `Run` on another scheduler, holds a pool thread. No `CreateNew(name, action)` overload; use `pool.Run(action)`.

### 3.7 Exceptions and logging

- **R-EXC-1** An exception thrown by a reaction ends that run. The reaction stays connected to every register it read up to the throw and reruns when one changes or on `Reaction.Trigger()`; if it threw before reading anything, only `Trigger()` reruns it. The loop continues.
- **R-EXC-2** "Logged" means raised through the static event `Reactive.UnhandledException` (`Action<Exception>`), unwrapped. With no handler a warning goes to the console. When a handler throws, a warning with both exceptions goes to the console and the loop continues.
- **R-EXC-3** Only exceptions from user code with no caller are logged: from a reaction (also a `Computed` function and the `Dispose` of its old value) or a queued action. The action of `Run` and of `CreateNew(name, action)` has a caller and is thrown again there (R-SCHED-12).
- **R-EXC-4** `ReactiveException` signals a usage error of the library; platform exceptions from a scheduling call, such as the WPF dispatcher's, propagate unchanged. It derives from `Exception`, has the constructors `()`, `(string)` and `(string, Exception)`, is thrown to the caller and is not logged. Section 9 lists every case. Every other exception, from .NET or user code including an overridden `Queue(Action)`, keeps its type and reaches its caller or `Reactive.UnhandledException`.

### 3.8 Computed values

- **R-COMP-1** `Reaction Reactor.Computed<T>(Register<T> register, Func<T> func, bool disposeOld = false)` adds one reaction, as `Add` does, that calls `func` and writes the result into `register`, an ordinary `Register<T>` you create and own. The write is a normal write: readers are triggered only when the result differs from the stored value.
- **R-COMP-2** The first run is queued. Until it has run, the register keeps the value it had; give it a sensible initial value.
- **R-COMP-3** The function is fixed; a null function writes `default(T)`. For another computation call `Computed` again.
- **R-COMP-4** An exception from `func` is an exception of the reaction (R-EXC-1); the register is unchanged.
- **R-COMP-5** With `disposeOld` true, an `IDisposable` old value is disposed after the new value is stored and the readers are triggered. An exception from that `Dispose` is an exception of the reaction.
- **R-COMP-6** On a disposed reactor `Computed` returns null. Disposing the returned reaction or its reactor stops the computation; the register keeps its last value.
- **R-COMP-7** Use `Computed` when readers care about a derived fact, such as whether a list is empty: they read that register instead of the source and run only when the fact changes.

### 3.9 Timed runs

Timed scheduling is built into the base `Scheduler` class, so every scheduler honours it, built-in or written by the user: `ThreadScheduler`, `PooledScheduler`, `DispatcherScheduler`, `WinFormsScheduler` and the Blazor schedulers for WebAssembly and Interactive Server (R-TIME-12).

- **R-TIME-1** By default a reaction has no delay and no suspension; a triggered reaction is queued and runs in its turn. Timing decides only when a reaction may run, not what counts as a trigger: a trigger during a suspension is still a trigger, and a triggered reaction runs once it is allowed to.
- **R-TIME-2** `Reaction.Trigger(TimeSpan ts = default)` triggers the reaction for a future time, `ts` from now: the reaction is queued at once with that time as its start time and does not run before then. `Trigger()` is the same call with no delay. If the reaction is triggered again before that time, by a register, by `Trigger()` or by `Trigger(TimeSpan)`, its start time becomes the earliest of now and the delays given, and it runs once. Future triggers coalesce: several lead to one run, at the earliest of their times. A reaction is queued at most once.
- **R-TIME-3** `Reaction.Suspend(TimeSpan duration)` suspends the reaction for `duration`. While suspended, the scheduler does not run it, whether or not it is queued; it stays subscribed as usual. Suspending does not queue the reaction. When the suspension ends, a queued reaction runs once, in its turn; one that is not queued does not run.
- **R-TIME-4** A new `Suspend(TimeSpan)` ends at the later of its own end and the end of the current suspension; a shorter one never shortens an existing one. A suspension that has ended is forgotten, and a later suspension starts from the moment it is requested.
- **R-TIME-5** A reaction queued while suspended, by an ordinary or a future trigger, waits until the suspension ends. With both a future start time and a suspension, the reaction runs at the later of the two.
- **R-TIME-6** `Trigger()`, `Trigger(TimeSpan)` and `Suspend(TimeSpan)` can be called from any thread, also from inside the reaction itself. On a disposed reaction they do nothing.
- **R-TIME-7** When a run of a reaction starts, its start time and its suspension are reset. A nested run in which the reaction runs itself (R-RXN-13) does not reset them; only the outermost run does. A reaction can therefore call `Trigger(TimeSpan)` or `Suspend(TimeSpan)` during its run, for its next run, for example to throttle its own next run.
- **R-TIME-8** `Reaction.Dispose()` clears the suspension, so the run that detaches the reaction is not held back. Once the reaction is disposed, or its scheduler is shutting down, a delayed trigger or a suspension causes no run.
- **R-TIME-9** `Reaction.Execute()` (R-RXN-12) overrides any timing: the reaction runs inline at once, even when suspended or waiting for a future start time. The suspension and start time it had before are cleared; a suspension or future start time that the run itself sets stays for its next run. A run that was waiting, now or for a future time, is gone (R-RXN-14).
- **R-TIME-10** `Scheduler.Queue(TimeSpan delay, Action action)` queues the action like `Queue(Action)` (R-SCHED-7), but the action does not run before `delay` has passed. `Reactor.Queue(TimeSpan delay, Action action)` does the same on the reactor's scheduler and drops it silently on a disposed reactor. A null action does nothing. The action records no reads, and an exception from it is logged (R-EXC-1).
- **R-TIME-11** An action still waiting for its delay when the shutdown begins does not run, and neither does a reaction waiting for a future start time or held by a suspension (R-SCHED-8).
- **R-TIME-12** Timed scheduling is built into the base `Scheduler` class, so every scheduler honours `Trigger(TimeSpan)`, `Suspend(TimeSpan)`, `RunAfter`, `RunNotBefore` and `Queue(TimeSpan, Action)`, built-in or written by the user. `PooledScheduler` waits for a delayed item on a `Timer`, so no pool thread is held while the item waits; `DispatcherScheduler` waits on a `DispatcherTimer`; `WinFormsScheduler` waits on a `System.Windows.Forms.Timer` on the UI thread, so the message loop is not held while the item waits; the scheduler that `AddFluorine()` registers for Blazor WebAssembly is a pooled scheduler and honours timed scheduling too; the Blazor circuit scheduler (Interactive Server) waits on a `Timer`, so nothing on the circuit is held while the item waits. A custom scheduler wakes its loop from `OnQueueModified` and takes due items with `Dequeue` (R-SCHED-11).
- **R-TIME-13** `Reaction.RunAfter(TimeSpan ts = default)` (static) calls `Trigger(ts)` on `Reaction.Current`, the running reaction, to queue its next run `ts` from now; outside a running reaction it does nothing. It is permissive: an ordinary trigger before `ts`, by a register or `Trigger()`, moves the start to now (R-TIME-2). Called on every run, it makes the reaction rerun periodically, at least once per `ts`, and sooner when a dependency changes.
- **R-TIME-14** `Reaction.RunNotBefore(TimeSpan ts)` (static) calls `Suspend(ts)` on `Reaction.Current`; outside a running reaction it does nothing. It is prohibitive: it queues nothing, and triggers during the hold run the reaction only when the hold ends (R-TIME-3, R-TIME-5). Called on every run, it limits the reaction to at most one run per `ts`. A reaction that calls both `RunAfter` and `RunNotBefore` runs at the later of the two times.

## 4. Collections

### 4.1 Common rules

- **R-COL-1** All collection types derive from `Register`. They can be read and written from any thread, and creating one needs no scheduler.
- **R-COL-2** A version property returns an immutable picture and records a whole-collection read: `Values` of a set (`SetVersion<T>`), `Entries` of a dictionary (`DictionaryVersion<TKey,TValue>`) and of a multi-dictionary (`MultiDictVersion<TKey,TValue>`), `Value` of an array and a list (`ReactiveArray<T>.Version`, `ReactiveList<T>.Version`). The same picture object is returned until the contents change.
- **R-COL-3** Reads on a picture record nothing. A picture keeps no older picture alive. A write that changes the contents publishes the new picture atomically: a reader sees the picture before or after the write.
- **R-COL-4** A write that leaves the contents unchanged stores nothing, publishes no picture, triggers nothing and returns false. An equal element, key or value added again, or a replaced value, keeps the stored instance.
- **R-COL-5** Presence reads: `Contains(item)` and `ContainsKey(key)` record a read on the presence of that one element or key, also when absent. Adding or removing it (also through `Clear`) triggers; other elements or keys, and replacing a value, do not.
- **R-COL-6** Value reads: `TryGetValue(key, out value)` and the dictionary indexer getter record a read on that key's value. Adding or removing the key, or changing its value, triggers; other keys do not. The indexer throws `KeyNotFoundException` for an absent key, after recording the read.
- **R-COL-7** Whole-collection reads trigger on every write that changes the contents: `Values` and `Count` of a set; `Entries`, `Keys`, `Values` and `Count` of a dictionary; `Entries`, `Keys`, `Count` and `KeyCount` of a multi-dictionary; `Value`, `Count` and `Length` of an array; `Value` and `Count` of a list; enumeration of any of them.
- **R-COL-8** `current.Diff(previous)` returns the net changes from `previous` to `current` as an array and changes neither picture. `previous` must be an earlier picture of the same collection object; a picture of another collection throws `ReactiveException`. Null counts as empty. The changes are `SetChange<T>` (`Kind`, `Item`, `Previous`), `DictChange<TKey,TValue>` (`Kind`, `Key`, `Value`, `PreviousValue`), `MultiDictChange<TKey,TValue>` (`Kind`, `Key`, `Value`), and the `Change` nested in `ReactiveArray<T>` and `ReactiveList<T>` (`Kind`, `Index`, `Value`, `Previous`). `ChangeKind` is `Added`, `Removed` or `Updated`.
- **R-COL-9** To follow a collection in a reaction, read its version property, call `current.Diff(seen)`, then store `seen = current` in a variable that outlives the run. Coalesced writes appear as net changes (add 1, add 2, remove 1 is `Added 2`). A run that returns before storing `seen` diffs against the older picture next time and misses nothing.
- **R-COL-10** `Apply(IEnumerable<change>)` on a set, dictionary or multi-dictionary executes the changes, normally a `Diff`, as a recipe with the comparer of the target, whatever collection the changes came from. All `Removed` steps run first, then all `Added`, then all `Updated`, each on the contents left by the steps before.
- **R-COL-11** `Apply` is strict. A `Removed` or `Updated` of an absent element or key, or an `Added` of a present one, throws `ReactiveException` and leaves the target unchanged. A null sequence throws `ArgumentNullException`.
- **R-COL-12** `Apply` and `Set` publish one picture, return true when the contents changed (otherwise nothing is published or triggered), and record no read. They trigger whole-collection reads once, presence reads for elements or keys added or removed, value reads for dictionary keys whose value changed, and group reads for multi-dictionary keys whose values changed. To mirror collection A into B, diff A's own pictures over time and `Apply` each diff to B.

### 4.2 Creating sets, dictionaries and multi-dictionaries

- **R-CREATE-1** A set is a `ReactiveHashedSet<T>` (no order, equality comparer) or a `ReactiveSortedSet<T>` (comparer order). A dictionary is a `ReactiveHashedDictionary<TKey,TValue>` or a `ReactiveSortedDictionary<TKey,TValue>` (ordered by key). Declare variables and parameters as `ReactiveSet<T>` and `ReactiveDictionary<TKey,TValue>` and create them with `Create`.
- **R-CREATE-2** `ReactiveSet<T>.Create(IComparer<T>)` returns a sorted set with that comparer: this is how to order by a key. `Create()` returns a hashed set with `EqualityComparer<T>.Default`; `Create(IEqualityComparer<T>)` a hashed set with that comparer; `Create(bool preferSorting)` a sorted set when `preferSorting` is true and `T` is comparable, else a hashed set. `ReactiveDictionary<TKey,TValue>.Create` has the same overloads on `TKey`.
- **R-CREATE-3** `Create(preferSorting: true)` suits types with a natural order. A type is comparable when it implements `IComparable<T>` or `IComparable`, is an enum, or is a `Nullable` of such a type. On any other type `preferSorting: true` quietly gives a hashed collection, and it is a preference: a `ReactiveSet<T>` or `ReactiveDictionary<TKey,TValue>` promises no order. To make the order a requirement, pass a comparer (R-CREATE-2).
- **R-CREATE-4** `StringComparer` is both an `IEqualityComparer<string>` and an `IComparer<string>`: cast it, `ReactiveSet<string>.Create((IEqualityComparer<string>)StringComparer.OrdinalIgnoreCase)`.
- **R-CREATE-5** No `Create` takes initial contents: create, then call `Set`, `Add` or `SetValue`.
- **R-CREATE-6** `ReactiveMultiDictionary<TKey,TValue>.Create(keyComparer, valueComparer)` exists in four overloads, each side either an `IEqualityComparer<>` (unordered) or an `IComparer<>` (ordered). `Create(bool preferSortedKeys = false, bool preferSortedValues = false)` orders a side when its preference is true and its type is comparable, and leaves it unordered otherwise. `KeysSorted` and `ValuesSorted` report the result.
- **R-CREATE-7** Unordered elements and keys are matched with the comparer's `Equals` and `GetHashCode`; ordered ones with the `IComparer`, which replaces them. Hash codes and comparison results must stay stable while the element or key is present. A null comparer means the default comparer of the type. Hashed collections expose `Comparer`.
- **R-CREATE-8** A hashed collection enumerates in no specified order. A sorted collection, its picture, and a sorted dictionary's `Keys` and `Values` enumerate in comparer order, and `Diff` lists its changes in that order.
- **R-CREATE-9** `Add` on a sorted set keeps the stored instance when the comparer reports zero. A sorted set accepts a null element only when its comparer does.
- **R-CREATE-10** Order by a key with a comparer on the key, not by making the element type `IComparable`: `ReactiveSet<Item>.Create(Comparer<Item>.Create((a, b) => a.Id.CompareTo(b.Id)))`. Elements the comparer reports as equal are one element (R-CREATE-9), so compare a value that is unique per element, such as an id, when two can share the sort key; for insertion order compare a sequence number the element holds. The compared value must not change while the element is in the collection (R-CREATE-7).

### 4.3 Sets

- **R-SET-1** `Add` returns false when the element is present; `Remove` returns false when it is absent. A set accepts null as an element.
- **R-SET-2** `bool Set(IEnumerable<T>)` makes the contents equal to the given elements and keeps the stored instance of each element already present. A null sequence throws `ArgumentNullException`.
- **R-SET-3** `SetVersion<T>` is an `IReadOnlyCollection<T>` with `Count`, `Contains`, enumeration and `Diff`.
- **R-SET-4** In a set `Diff`, `Added` and `Removed` carry the element in `Item` and `default(T)` in `Previous`. `Updated` means both pictures hold an equal element as different instances of a reference type: `Item` is the instance in the newer picture, `Previous` the older one.
- **R-SET-5** `Apply` on a set: `Added` adds, `Removed` removes, `Updated` stores the given `Item` in place of the stored instance.

### 4.4 Dictionaries

- **R-DICT-1** A null key throws `ArgumentNullException`, on the dictionary and on its picture; a null value is allowed and values are compared with `object.Equals`.
- **R-DICT-2** `Add(key, value)` returns false when the key is present and leaves its value. `SetValue(key, value)` and the indexer setter add or replace; `SetValue` returns true when the contents changed. `SetValue(key, value, out old)` also yields the stored value, or `default(TValue)` for an absent key, read without recording. `Remove(key)` returns false when the key is absent.
- **R-DICT-3** `DictionaryVersion<TKey,TValue>` is an `IReadOnlyDictionary<TKey,TValue>` with `Diff`; its indexer throws `KeyNotFoundException` for an absent key.
- **R-DICT-4** In a dictionary `Diff`, `Value` is the new value (`Added`, `Updated`) or the value that left (`Removed`); `PreviousValue` is the replaced value for `Updated` and `default(TValue)` otherwise.
- **R-DICT-5** `Apply` on a dictionary: `Added` adds, `Removed` removes, `Updated` stores the given `Value`. A null key throws `ArgumentNullException`.

### 4.5 Multi-dictionaries

- **R-MDICT-1** `ReactiveMultiDictionary<TKey,TValue>` keeps a set of values for each key. A key with one of its values is a pair. A key is present while at least one value is stored under it. `Count` is the number of pairs, `KeyCount` the number of keys.
- **R-MDICT-2** A null key throws `ArgumentNullException`, also in `Set` and `Apply`. A value may be null when its side's comparer accepts it.
- **R-MDICT-3** `Add(key, value)` returns false when the pair is present. `Remove(key, value)` returns false when the pair is absent. `Remove(key)` removes the key with all its values and returns false when the key is absent. `Clear()` removes everything. `Set(IEnumerable<KeyValuePair<TKey,TValue>>)` makes the pairs equal to the given pairs, keeping the stored instance of pairs already present (null throws `ArgumentNullException`).
- **R-MDICT-4** `MultiDictVersion<TKey,TValue>` offers `Count`, `KeyCount`, `Keys`, `ContainsKey`, `Contains(key, value)`, `TryGetValues(key, out SetVersion<TValue>)` (the values of a key as a picture), enumeration of the pairs, and `Diff`.
- **R-MDICT-5** `ContainsKey(key)` records a presence read. `TryGetValues` and `Contains(key, value)` record a read on the whole group of that key, also when the key is absent: adding or removing the key, or any change to its values (also a value other than the one asked about), triggers. `Entries`, `Keys`, `Count`, `KeyCount` and enumeration record a whole-collection read.
- **R-MDICT-6** A multi-dictionary `Diff` reports only `Added` and `Removed`, with `Key` and `Value`. A pair present in both pictures is no change; an equal value held as a different instance of a reference type is `Removed` (old instance) and `Added` (new).
- **R-MDICT-7** `Apply` on a multi-dictionary: `Added` adds the pair, `Removed` removes it, `Updated` throws `ReactiveException`.
- **R-MDICT-8** Enumeration yields pairs key by key, in key order when keys are ordered and in value order within a key when values are ordered; `Diff` follows that order.

### 4.6 Arrays and lists

- **R-ARR-1** `ReactiveArray<T>` has a fixed length; an index is a slot, and writing one slot moves no other. `new ReactiveArray<T>(int length)` fills the slots with `default(T)` (a negative length throws `ArgumentOutOfRangeException`); `new ReactiveArray<T>(IEnumerable<T>)` stores the sequence in order (null throws `ArgumentNullException`). Construction triggers nothing. `Length` and `Count` are equal.
- **R-ARR-2** The indexer getter records a read on that slot; changing that slot triggers, another slot does not. An index outside `0 .. Length - 1` throws `ArgumentOutOfRangeException`, records nothing and publishes nothing. The setter and `SetValue(index, value)` replace the slot (`SetValue` returns true when the picture changed; `SetValue(index, value, out old)` also yields the stored value without recording). An equal write changes nothing. Values are compared with `object.Equals`.
- **R-ARR-3** `Value`, `Count`, `Length` and enumeration record a whole-array read. The picture has `Count`, an indexer (`ArgumentOutOfRangeException` outside the picture), enumeration in index order, and `Diff`.
- **R-ARR-4** An array `Diff` works by index, in index order: `Updated` where both pictures have the index and the values differ, `Added` past the older length, `Removed` past the newer length. `Value` is the new value (the departed one for `Removed`); `Previous` is the replaced value for `Updated`, else `default(T)`.
- **R-LIST-1** `ReactiveList<T>` is a variable-length sequence with the picture, thread and version rules of the array. `Add` appends; `Insert(index, item)` inserts and shifts later positions (the index may be `Count`); `RemoveAt(index)` deletes and shifts; `Remove(item)` deletes the first element `object.Equals` accepts and returns false when there is none; `Clear` drops everything (clearing an empty list triggers nothing); `IndexOf` returns the first matching index or `-1`.
- **R-LIST-2** An index below zero, or past the end for a write, throws `ArgumentOutOfRangeException` and records nothing. The indexer getter records a read on that position and then throws when it is past the end; a later write triggers it when a value appears or changes there.
- **R-LIST-3** A position watch follows the index, not the element that moved. `Insert` or `RemoveAt` triggers a watched index at or after the edit when the value now there differs, including when the position becomes present or absent. Earlier indexes, and equal values left in place by the shift, are not triggered.
- **R-LIST-4** `Value`, `Count`, `IndexOf` and enumeration record a whole-list read. `Contains(item)` records a read on whether the value occurs at least once: it triggers when the number of `object.Equals` matches goes from zero to one or from one to zero (also through `Clear`), not for a further copy or for removing one copy while another remains. `GetHashCode` must agree with that equality and stay stable while the value is present.
- **R-LIST-5** A list `Diff` is the array's index picture: a middle insert appears as `Updated` at the shifted indexes plus `Added` at the new tail.

### 4.7 Queues

- **R-QUEUE-1** `ReactiveQueue<T>` is a double-ended queue, first in, first out by default. `PushBack` adds at the tail, `PushFront` adds at the head. `PopFront` and `TryPopFront` take from the head, `PopBack` and `TryPopBack` take from the tail. `Count` is the number of elements; `Clear` removes all. Constructors: parameterless, or with initial contents, head first (null throws `ArgumentNullException`); construction triggers nothing. Elements are not compared. All members can be called from any thread; creation needs no scheduler.
- **R-QUEUE-2** `PopFront` and `TryPopFront` record a read on whether a new element is available at the head, also when the queue is empty; `PopBack` and `TryPopBack` record the same read at the tail. `TryPopBack` and `TryPopFront` return false on an empty queue; `PopFront` and `PopBack` throw `InvalidOperationException` after recording the read. `Count` records a read on the number of elements. `PushBack`, `PushFront` and `Clear` record nothing.
- **R-QUEUE-3** A write triggers the readers of an end when that end changes: an element is added or taken there, or the queue becomes empty or non-empty. Each end wakes only its own readers. `PushBack` triggers the head only when the queue was empty, and always the tail. `PushFront` always triggers the head, and the tail only when the queue was empty. Every pop triggers its own end, including the pop that empties the queue; a pop that empties the queue also triggers the other end. A reaction that pops one element per run takes buffered elements one per run and runs once more after the last, when `TryPopFront` returns false; a reaction that drains the queue in one run gets one follow-up run that finds it empty. A run that calls no pop method drops the watch on the ends.
- **R-QUEUE-4** Each element is taken by exactly one pop, at either end, from a reaction or outside one. Pushes from one thread keep their order. Which of several popping reactions takes an element is not specified.
- **R-QUEUE-5** Every write that changes the number of elements triggers the readers of `Count`. `Clear` on a non-empty queue triggers both ends and `Count`; on an empty queue it triggers nothing.
- **R-QUEUE-6** For last in, first out, add with `PushBack` and take with `PopBack` or `TryPopBack`. For urgent items, add with `PushFront` so they are taken before the queued ones.

## 5. AutoNotify and reactive methods

- **R-AN-1** `AutoNotify` implements `INotifyPropertyChanged` and `IDisposable` and derives from `Reactor`, so `Add`, `Computed`, `Queue`, `Name` and `Dispose` are available on the model (a property named `Name` hides `Reactor.Name`). `new AutoNotify()` creates its reactor on `Scheduler.Current` with `keepAlive: false` (R-RXN-9), so an object nothing references any more can be collected without being disposed. An object that nobody references is collected even if a `[Reactive]` method has a side effect, such as logging, so keep a reference to objects that must keep working. When the thread has no scheduler it uses `Scheduler.Default`, and throws `ReactiveException` only when both are null (R-RXN-3).
- **R-AN-2** Default style: a stored property is `[Reactive] public partial T Name { get; set; }` (R-RM-4) and a derived value is a getter marked `[AutoNotify]`. `[AutoNotify]` (`AutoNotifyAttribute`) marks a property of a class derived from `AutoNotify`; use it by hand on a property over your own `Register<T>` when the generator is not available, and store the value as given (`set => _name.Value = value`, no null-to-empty coercion). The mark persists in derived classes, including overrides; a property declared with `new` is marked only if it carries `[AutoNotify]` itself.
- **R-AN-3** For every marked property, one reaction reads the getter and runs on the model's scheduler, so `PropertyChanged` is raised on that thread. Every run records its reads and compares the getter value with the previously recorded one by `Equals`; when they differ it raises `PropertyChanged` with the property name and stores the new value.
- **R-AN-4** The first run is queued and happens after the derived constructor has finished. The initial value is established when observation begins, no later than when the first handler attaches, and raises no event; a change after a handler attaches is notified even before the first queued run. Property reactions are created when the first handler attaches, so unbound objects cost none.
- **R-AN-5** Construct the model on the thread whose scheduler should raise `PropertyChanged`: for WPF bindings the dispatcher thread, after `DispatcherScheduler.AttachToCurrent()`. A write from any thread still queues the notification on the model's scheduler.
- **R-AN-6** `Dispose()` disposes the reactor; no further notifications are raised. Disposing twice is harmless. `Dispose` is how to stop notifications early; it is not required for the object to be freed (R-AN-1, R-RXN-9).
- **R-RM-1** `[Reactive]` on a parameterless `void` instance method, public or not, marks it for `Reactor.AddReactiveMethods(object instance)`. The call walks the instance type and its bases and adds each marked method as one reaction named after the method, with its first run queued. The `AutoNotify` constructor calls `AddReactiveMethods(this)`; any reactor can scan any object.
- **R-RM-2** A virtual method is one reaction, and the override on the instance runs, also when the override is not marked. A method declared with `new` is a separate reaction, added only if marked. An abstract marked method runs its most derived override. Methods with parameters, a non-void return, generic parameters or no `[Reactive]` are ignored.
- **R-RM-3** A null `instance` throws `ReactiveException`; a disposed reactor adds nothing. An exception from the method reaches the reaction as thrown, not wrapped in `TargetInvocationException`.
- **R-RM-4** `[Reactive]` on a `partial` property with empty `get` and `set` (or `init`) accessors is completed by the analyzer assembly `Fluorine.Generators.dll` (netstandard2.0): it adds a `Register<T>` field (camel-cased name, `_name` or a numbered suffix if taken), the accessors and `[AutoNotify]`. The setter stores the value as given. The register starts at `default(T)`; assign an initial value in the constructor. The containing type is a partial class, record or struct. Setup: the consuming project uses `<LangVersion>13</LangVersion>` (or later) and references the generator as an analyzer, not as a library: `<Analyzer Include="lib\Fluorine.Generators.dll"/>` for the DLL, or `<ProjectReference Include="..\Fluorine.Generators\Fluorine.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false"/>` for the source. Without the generator DLL write the registers by hand (R-AN-2).
- **R-RM-5** The generator reports errors `FLUORINE001` (property not `partial`), `FLUORINE002` (containing type not partial), `FLUORINE003` (not an instance property with empty accessors), `FLUORINE004` (static). Other `[AutoNotify]` properties are handled by `AutoNotify` at run time.

## 6. WPF and WinForms

- **R-WPF-1** The UI thread needs a scheduler before any reactor, `AutoNotify` or `FormsReactor` is created. WPF: `DispatcherScheduler.AttachToCurrent()` in `App.OnStartup`, `Reactive.Shutdown()` in `App.OnExit`. WinForms: `WinFormsScheduler.AttachToCurrent()` in `Form.OnLoad`, `Reactive.Shutdown()` after `Application.Run` returns.
- **R-WPF-2** A thread has one scheduler, so a WPF window and a WinForms form on one model run on separate threads. Registers can be written from either.
- **R-WPF-3** `ObservableCollectionConverter` is a one-way `IValueConverter` for `ItemsSource`. Declare it in resources (`<fluorine:ObservableCollectionConverter x:Key="ToObservableCollection"/>`) and bind the reactive collection itself, as a get-only property: `ItemsSource="{Binding Tags, Converter={StaticResource ToObservableCollection}}"`. It accepts `ReactiveHashedSet<T>`, `ReactiveSortedSet<T>`, `ReactiveHashedDictionary<TKey,TValue>` and `ReactiveSortedDictionary<TKey,TValue>`; another value throws `InvalidOperationException`, null gives null. `ConvertBack` throws `InvalidOperationException`. Each `Convert` builds a new collection.
- **R-WPF-4** The collection is built on the thread that runs `Convert` (the dispatcher thread) and creates its own reactor there. Its reaction starts when the first `CollectionChanged` handler attaches, fills the collection from the current picture, and stops when the last handler leaves. Each run applies the net changes since the last. Only that reaction writes the collection; an outside `Add`, `Clear` and so on throws `InvalidOperationException`.
- **R-WPF-5** Set views: a hashed set appends on `Added`, moves the last item into the gap on `Removed`, replaces in place on `Updated`; a sorted set stays in comparer order (insert at the sorted position, remove and shift, replace in place).
- **R-WPF-6** For a dictionary, `ConverterParameter` is `DictionaryViewMode.Pairs` (default, `KeyValuePair<TKey,TValue>`), `Keys` or `Values`, as the enum or its name (case-insensitive; an unknown name throws `ArgumentException`). A hashed view appends on `Added` and fills the hole from the end on `Removed`; a sorted one stays in key order. A value change updates the item in a `Values` or `Pairs` view and leaves a `Keys` view alone.
- **R-FORMS-1** `FormsReactor` is a `Reactor` for WinForms controls; `FormsReactor()` uses `Scheduler.Current`, `FormsReactor(Scheduler)` the given one; when that scheduler is null it uses `Scheduler.Default`, and throws `ReactiveException` only when both are null (R-RXN-3). Both keep the reactor alive until `Dispose` or shutdown; there is no `keepAlive` constructor. Create it on the UI thread after `WinFormsScheduler` is attached. Each `Bind*` adds a reaction whose read function runs while recording, and the control is assigned inside a pause. A null argument throws `ArgumentNullException`.
- **R-FORMS-2** One way: `BindText(Control, Func<string> read)`, `BindText<T>(Control, Func<T> read, TextConverter<T>)`. Two way: `BindText(TextBoxBase, Func<string> read, Action<string> write)`, `BindText<T>(TextBoxBase, Func<T> read, Action<T> write, TextConverter<T>)`. A two-way box writes the model from `TextChanged`, stays quiet while the reaction assigns, and skips the assignment when the box already shows the formatted text, so the caret stays.
- **R-FORMS-3** `TextConverter<T>(Func<T,string> format, TryParseText<T> tryParse)` has `Format(T)` and `TryParse(string, out T)`. When `TryParse` returns false, `write` is not called: text that is not a value yet, such as `""` or `"1-"`, stays on screen and the model keeps its last value.
- **R-FORMS-4** `TextConverters` has `String`, `Boolean`, the integer types, `Single`, `Double` and `Decimal` (current culture on each call), and `ByteIn` … `DecimalIn` methods taking an `IFormatProvider`.
- **R-FORMS-5** `BindVisible(Control, Func<bool>)` and `BindEnabled(Control, Func<bool>)` set the control only, comparing against the last value they wrote, because the control's own getters report the parents too.
- **R-FORMS-6** `Dispose()` unhooks every `TextChanged` and `Disposed` handler, then disposes the reactions. Dispose it before the child controls, because a reaction must not assign into a disposed box. When a bound control is disposed first, its binding is unhooked and its reaction disposed.

## 7. Common mistakes

Do this, not that:
- Read registers inside the reaction, `Computed` function or `[AutoNotify]` getter, not in an event handler or after an `await` (R-READ-2, R-READ-9).
- Expect effects after the queue turn: a write returns before any reaction runs (R-TRIG-1).
- Use `ReactiveQueue<T>` when every item must be handled (R-TRIG-3).
- Replace stored objects with new instances; do not mutate them in place (R-REG-6).
- Create collections with `ReactiveSet<T>.Create(...)` and `ReactiveDictionary<TKey,TValue>.Create(...)` (R-CREATE-1).
- Feed `Apply` a `Diff` of the same source collection; find changes with `newer.Diff(older)` on pictures of one collection (R-COL-8, R-COL-11).
- Write controls inside reactions or `Queue` actions only (R-SCHED-7); queue dialogs, never `ShowDialog` in a reaction (R-SCHED-6).
- Create the scheduler first (R-RXN-3); do the work that must happen, then end with `Reactive.Shutdown()`: work still queued at the request does not run (R-SCHED-8, R-SCHED-12). An `AutoNotify` object needs no `Dispose` to be freed (R-AN-1). A plain `Reactor` lives until `Dispose` or shutdown unless created with `keepAlive: false`. `Dispose` a reactor to stop its reactions early (R-RXN-9).
- Attach `Reactive.UnhandledException` at startup (R-EXC-2).

## 8. Patterns

**Console app with a `ThreadScheduler`**

```csharp
using System;
using System.Threading;
using Fluorine;

class Program
{
    static void Main()
    {
        Reactive.UnhandledException += ex => Console.Error.WriteLine(ex);

        Scheduler loop = ThreadScheduler.CreateNew("loop");
        var first = new Register<string>("Ada");
        var last = new Register<string>("Lovelace");

        var reactor = new Reactor(loop);
        reactor.Add("full name", () =>
            Console.WriteLine(first.Value == "" ? "Must have a first name" : first.Value + " " + last.Value));

        Thread.Sleep(100);
        last.Value = "Byron";      // the run happens on "loop"
        first.Value = "Augusta";
        Thread.Sleep(100);

        loop.Run(() => { });       // returns when the queued run has finished
        Reactive.Shutdown();       // stops "loop", disposes reactor
    }
}
```

**WPF view model, startup and exit**

```csharp
using System.Windows;
using Fluorine;

public partial class PersonViewModel : AutoNotify
{
    [Reactive] public partial string First { get; set; }
    [Reactive] public partial string Last { get; set; }
    [AutoNotify] public string FullName => First + " " + Last;

    public PersonViewModel()
    {
        First = "Ada";
        Last = "Lovelace";
    }
}

public class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherScheduler.AttachToCurrent();               // before the view model
        new Window { DataContext = new PersonViewModel() }.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Reactive.Shutdown();
        base.OnExit(e);
    }
}
```

XAML: `<TextBox Text="{Binding First, UpdateSourceTrigger=PropertyChanged}"/>`

Project file of the application (C# 13 for `partial` properties; the generator is an analyzer):

```xml
<PropertyGroup>
  <OutputType>WinExe</OutputType>
  <TargetFramework>net8.0-windows</TargetFramework>
  <UseWPF>true</UseWPF>
  <LangVersion>13</LangVersion>
</PropertyGroup>
<ItemGroup>
  <Reference Include="Fluorine"><HintPath>lib\Fluorine.dll</HintPath></Reference>
  <Reference Include="Fluorine.Wpf"><HintPath>lib\Fluorine.Wpf.dll</HintPath></Reference>
  <Analyzer Include="lib\Fluorine.Generators.dll"/>
</ItemGroup>
```

**WinForms form with `FormsReactor`**

```csharp
using System;
using System.Windows.Forms;
using Fluorine;

public sealed class Model
{
    public readonly Register<string> Name = new Register<string>("Ada");
    public readonly Register<int> Age = new Register<int>(36);
}

public sealed class EditorForm : Form
{
    readonly Model _model;
    readonly TextBox _name = new TextBox { Top = 10 };
    readonly TextBox _age = new TextBox { Top = 40 };
    readonly Label _status = new Label { Top = 70 };
    FormsReactor _forms;

    public EditorForm(Model model)
    {
        _model = model;
        Controls.AddRange(new Control[] { _name, _age, _status });
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        WinFormsScheduler.AttachToCurrent();      // the message loop is running now
        _forms = new FormsReactor();
        _forms.BindText(_name, () => _model.Name.Value, v => _model.Name.Value = v);
        _forms.BindText(_age, () => _model.Age.Value, v => _model.Age.Value = v, TextConverters.Int32);
        _forms.BindText(_status, () => _model.Age.Value >= 18 ? "adult" : "minor");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _forms?.Dispose();         // before the child controls
        base.Dispose(disposing);
    }

    [STAThread]
    static void Main()
    {
        Application.Run(new EditorForm(new Model()));
        Reactive.Shutdown();
    }
}
```

**Computed value**

```csharp
var count = new Register<int>();
var isEmpty = new Register<bool>(true);
reactor.Computed(isEmpty, () => count.Value == 0);
reactor.Add(() => hint.Visible = isEmpty.Value);   // runs only when isEmpty changes
```

**Mirror a set with `Diff` and `Apply`**

```csharp
var source = ReactiveSet<string>.Create();
var mirror = ReactiveSet<string>.Create(preferSorting: true);
SetVersion<string> seen = null;                      // outlives the runs

reactor.Add(() =>
{
    SetVersion<string> current = source.Values;      // whole-set read
    mirror.Apply(current.Diff(seen));                // null seen counts as empty
    seen = current;
});

source.Set(new[] { "Ada", "Byron" });                // mirror follows
```

**Queue consumer**

```csharp
var jobs = new ReactiveQueue<string>();
reactor.Add("worker", () =>
{
    while (jobs.TryPopFront(out string job))
        Console.WriteLine("handling " + job);
});

jobs.PushBack("a");                                      // any thread
jobs.PushBack("b");
```

**Queue as a stack**

```csharp
var steps = new ReactiveQueue<string>();
reactor.Add("undo", () =>
{
    if (steps.TryPopBack(out string step))           // last pushed first
        Console.WriteLine("undo " + step);
});

steps.PushBack("a");
steps.PushBack("b");                                     // undo b, then undo a
```

## 9. Exceptions

`ReactiveException` is thrown to the caller and not logged (R-EXC-4). Every case:

| Case | Thrown by | Rule |
|---|---|---|
| Reactor on a thread without a scheduler, and `Scheduler.Default` null | `Reactor()`, `Reactor(bool)` | R-RXN-3 |
| Null scheduler, and `Scheduler.Default` null | `Reactor(Scheduler)`, `Reactor(Scheduler, bool)` | R-RXN-3 |
| `Run` on a scheduler that finishes before the action ran | `Scheduler.Run(Action)`, `Scheduler.Run<T>(Func<T>)` | R-SCHED-12 |
| Second scheduler on a thread | `AttachToCurrent` of another type; constructing a second scheduler | R-SCHED-4 |
| Reaction started while another one records on the thread | the nested reaction start | R-SCHED-6 |
| `Execute` off the logical thread of the reaction's scheduler, or while a reaction records, before the shutdown began | `Reaction.Execute()` | R-RXN-12 |
| No WinForms context | `WinFormsScheduler.AttachToCurrent()` | R-SCHED-4 |
| Creating a second pooled scheduler before the first has finished its shutdown | `PooledScheduler.CreateNew` | R-SCHED-14 |
| `Diff` against a picture of another collection | `Diff` of a set, dictionary or multi-dictionary | R-COL-8 |
| `Apply` step that does not fit the target | `Apply` of a set, dictionary or multi-dictionary | R-COL-11 |
| `Updated` change | `Apply` of a multi-dictionary | R-MDICT-7 |
| Null `instance` | `Reactor.AddReactiveMethods` | R-RM-3 |
| No scheduler, and `Scheduler.Default` null | `AutoNotify()`, `FormsReactor()`, `FormsReactor(null)` | R-AN-1, R-FORMS-1 |

Standard .NET exceptions:

| Exception | Cause | Rule |
|---|---|---|
| `ArgumentNullException` | null sequence for `Set`, `Apply` or a constructor; null dictionary or multi-dictionary key; null argument of a `FormsReactor.Bind*` | R-COL-11, R-DICT-1, R-MDICT-2, R-FORMS-1 |
| `KeyNotFoundException` | indexer of a dictionary or its picture, absent key | R-COL-6, R-DICT-3 |
| `ArgumentOutOfRangeException` | array or list index out of range; negative array length | R-ARR-1, R-ARR-2, R-LIST-2 |
| `InvalidOperationException` | `ReactiveQueue.PopFront` or `PopBack` when empty; `ObservableCollectionConverter` with an unsupported value, a write to its collection, or `ConvertBack` | R-QUEUE-2, R-WPF-3, R-WPF-4 |
| `ArgumentException` | `ConverterParameter` string naming no `DictionaryViewMode`; null or empty name in `CreateNew` | R-WPF-6, R-SCHED-3, R-SCHED-14 |
| any exception of user code | reaction, `Computed` function, queued action: raised through `Reactive.UnhandledException`; the action of `Run` or `CreateNew(name, action)` is thrown again in the caller | R-EXC-1, R-EXC-3, R-SCHED-12 |

## 10. Index

Every public member also has an XML doc comment in the shipped `Fluorine*.xml`. The repository (github.com/flintvane/fluorine) has one topic page per subject in `docs/topics/`.

## 10. Fluorine for Python (`python/`)

Zero-dependency Python 3.12+ port in `python/src/fluorine/` with inline type hints (`Register[T]`).

- **Package & install:** `pip install -e ./python`; import from `fluorine`.
- **Schedulers:** `Scheduler(name=..., clock=None, max_batch_seconds=0.008, max_batch_items=64)` owns a dedicated daemon thread by default (blocking `scheduler.run(fn)`, inline if called on its own thread). Passing `FakeClock()` runs deterministically without a thread (`flush()`, `drain()`, `advance(seconds)`). `AsyncioScheduler(loop=None)` runs turns on an `asyncio` event loop (`run_async`, `wait_finished_async`). Ambient state (`Scheduler.current`, `Reaction.current`, `Reaction.is_recording`) uses `contextvars`.
- **Time unit:** monotonic `float` seconds (also accepts `datetime.timedelta`).
- **Registers & equality:** `Register[T](initial, name=..., equals=...)`. Default equality is `==` with `NaN == NaN` treated as equal.
- **Reactors & reactions:** `Reactor(scheduler=None, keep_alive=True)` resolves `scheduler` → `Scheduler.current` → `Scheduler.default` (raises `ReactiveException` if none). Supports `add`, `computed(reg, fn, dispose_old=False)`, `when(cond, action)` (queued first check, disposes before action, action runs paused), `add_reactive_methods(obj)` for `@reactive`-decorated methods, `clear()`, `dispose()`, and context manager `with Reactor(...) as r:`. Weak reactors (`keep_alive=False`) are held weakly by the scheduler and its queue (collected on `gc.collect()` in CPython).
- **Pause:** `with Reaction.pause():` (reentrant, bound to its run) and `Reaction.pause(fn)`.
- **No-`.value`:** `reactive_field(initial)` descriptor, `ReactiveObject` base class, and `unwrap(obj)` proxy; only plain `Register` instances are unwrapped (collections remain intact).
- **Collections:** all 10 ported (`ReactiveList`, `ReactiveArray`, `ReactiveQueue`, `ReactiveSet`, `ReactiveSortedSet`, `ReactiveHashedSet`, `ReactiveDictionary`, `ReactiveSortedDictionary`, `ReactiveHashedDictionary`, `ReactiveMultiDictionary`), with immutable `*Version` snapshots, `diff(previous)`, `ChangeKind`, persistent B+ tree (`block_tree.py`), and persistent 32-way HAMT (`hash_trie.py`).
