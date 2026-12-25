# Fluorine: C# Realisation (DRAFT 0.6)

Author: Werner Van Belle, with help from the latest xAI LLM models.

Status: draft (2026-10-21). This document refines `semantics.md` for C# / .NET. Rule numbers in parentheses, such as (3.1b), refer to `semantics.md`. Everything in `semantics.md` applies; this document only adds detail and stricter rules.

The target framework is .NET Framework 4.8.

## 1. Registers

**Types**
The classes below are the standard realisation of a register. Other storage models are allowed, for example a register that is a struct holding an index into a large matrix, as long as they obey the same rules: reading records the read, a change triggers the connected reactions, values do not tear, and every register has its own critical section.

1.1 `Register` is the base class for a register without a value. It remembers which reactions have read it (12.8).
1.2 `Register<T>` derives from `Register`. It adds the typed value and the equality.

**Reading and triggering**
1.3 `Register.RecordRead()` subscribes `Reaction.Current` (2.18) to the register. If `Reaction.IsRecording` is false, it does nothing.
1.4 `Register.TriggerReactions()` triggers every reaction connected to the register. It can also be called by the user.
1.5 `RecordRead()` and `TriggerReactions()` can both be called from any thread (13.2).

**Register<T>**
1.6 `Register<T>` has an empty constructor. It initializes the backing value with `default(T)` (3.1a).
1.7 `Register<T>` has a constructor that takes an initial value. The value is stored without triggering anything.
1.8 `Value` is a property. The getter calls `RecordRead()` and then returns the stored value. The setter performs a write as described in 3.1b.
1.9 `Register.Name` is a settable property, for logs and debugging (15.3).
1.10 The name is always kept.
1.11 Registers can be inherited.
1.12 The backing value of the `Value` property is protected. It is only available to inheritors that want to specialize further.
1.13 The constructors, and the getter and setter of `Value`, can be called from any thread.
1.14 `bool SetValue(T newValue)` writes like the setter and returns true if the value was changed.
1.15 `bool SetValue(T newValue, out T oldValue)` does the same, and `oldValue` holds the value the register had before. It is set also when the method returns false. The method records no read: `oldValue` is an untracked read, intended for disposing or releasing the old value, not for control flow in a reaction.

**Equality**
1.16 Equality is `object.Equals(value, stored)` (3.1).
1.17 An exception thrown by the equality check reaches the caller of the write. Nothing is stored and nothing is triggered (3.1c).

**Atomic values**
1.18 A value of a value type is assigned without tearing (13.1). Where the type is larger than what the platform replaces atomically, the assignment can be performed under the same lock as the register has. For smaller types, a compare-and-swap can be used.

## 2. Reactors and reactions

**Reactors**
2.1 A reactor is associated with exactly one scheduler. It offers the same queueing interface as a scheduler (12.4). `Reactor.Queue(Action)` queues the action on the reactor's scheduler (3.3). On a disposed reactor it does nothing.
2.2 `Reactor()` creates a reactor on `Scheduler.Current`, or on `Scheduler.Default` when `Scheduler.Current` is null, captured at creation (11.2, 3.13a). When both are null, it throws `ReactiveException` (11.4, 15.2).
2.3 `Reactor(Scheduler scheduler)` creates a reactor on the given scheduler, or on `Scheduler.Default` when `scheduler` is null (3.13a). When both are null, it throws `ReactiveException` (11.4, 15.2).
2.4 A reactor created on a scheduler that has started its shutdown or has shut down is created without an error, and it behaves as a disposed reactor: `Add` creates nothing and returns null (2.9, 11.15).
2.5 `Reactor.Name` is a settable property, for logs and debugging.
2.5a `Reactor(bool keepAlive)` and `Reactor(Scheduler scheduler, bool keepAlive)` create a reactor like 2.2 and 2.3. With `keepAlive: false` the scheduler holds the reactor weakly (12.13), and queued runs of its reactions, immediate or timed, do not keep it alive. The constructors without `keepAlive` keep the reactor alive.

**Creating reactions**
2.6 Reactions are only created through a reactor.
2.7 `Reactor.Add(lambda)` and `Reactor.Add(name, lambda)` create a reaction, queue its first run on the scheduler of the reactor, and return the `Reaction`.
2.7a `Reactor.When(Func<bool> condition, Action action)` creates a one-shot reaction on the reactor that watches `condition`. On each run it evaluates `condition` with recording active; once `condition` returns true, the reaction disposes itself and runs `action` once with recording paused (2.24). Disposing the reactor cancels a wait that has not fired yet (2.11), and on a disposed reactor nothing is created (2.9). Exceptions from `condition` or `action` are handled like any reaction exception (8.1).
2.8 A reaction never runs inline, also not when the caller is on the scheduler thread, except through `Reaction.Execute()` (3.19).
2.9 `Add` on a disposed reactor creates nothing and returns null. It is not an error and is not logged (12.12).
2.10 A reaction always has a reactor (12.2). "The scheduler of a reaction" means the scheduler of the reactor the reaction belongs to.
2.11 Disposing the reactor disposes all its reactions (12.3).
2.12 Disposing a reaction removes it from its reactor (12.2).

**Lambda**
2.13 The lambda of a reaction is fixed at creation (12.10). A null lambda is treated as a lambda with an empty code block (12.9).
2.14 It is not expected that the lambda is executed solely as that reaction (12.11). The same code may be called as an ordinary call, in which case nothing is recorded.

**Reaction**
2.15 `Reaction.Trigger()` queues a run on the scheduler of the reaction and returns immediately (4.6). It raises no exception of its own (1.8), and on a disposed reaction it does nothing (12.6).
2.16 `Reaction.Name` is the name given to `Add` (15.3).
2.17 `Reaction.Dispose()` sets the lambda to null and queues the reaction as a normal run. The run with the null lambda reads nothing, so dependency maintenance (7.3) detaches the reaction from all its registers (14.5). It can be called from any thread, and disposing twice is harmless (12.6).
2.18 `Reaction.Current` is a public static property. It returns the reaction that is running on this thread, whether it is paused or not, or null when none is running. Reads are attributed to it while `Reaction.IsRecording` is true (1.3).

**Pause**
2.19 Pausing stops recording reads of the running reaction on this thread (1.3, 9.1). There are no standalone `PauseRecording` or `ContinueRecording` methods; pausing is scoped through `Reaction.Pause` (2.24).
2.21 Pausing is logically associated with the running reaction. Outside a running reaction, pausing has no effect (2.24).
2.22 `Reaction.IsRecording` is a public static property. It returns true when a reaction is running on this thread and is not paused, that is, when a read on this thread is recorded now. It returns false outside a reaction and while the running reaction is paused.
2.23 Any unended pause ends with the running reaction (9.3), so an undisposed handle from `Reaction.Pause()` never leaves a later reaction paused.
2.24 Pausing is offered in three forms: `Reaction.Pause()` pauses recording and returns an `IDisposable` that resumes recording when disposed; `Reaction.Pause(Action)` and `Reaction.Pause<T>(Func<T>)` pause, run the delegate, and resume in a `finally` block. Pauses are reentrant (9.2) and safe to use in `using (Reaction.Pause())`, including outside a running reaction.

**Timed runs**

2.25 By default a reaction has no delay and no suspension. `Reaction.Trigger()` queues a run as described in 2.15 (md 16.1).

2.26 `Reaction.Trigger(TimeSpan delay)` triggers the reaction for a future time, a positive time span from now. The reaction is queued at once, with a start time `delay` from now, and the scheduler does not run it before then. `Trigger()` is the same call with no delay (md 16.7).

2.27 If a reaction queued for a future time is triggered again before that time, by a register, by `Trigger()` or by `Trigger(TimeSpan)`, its start time becomes the earliest of now and the delays given. It runs once (md 16.7, 16.8).

2.28 `Reaction.Suspend(TimeSpan duration)` suspends the reaction for that duration, a positive time span. While it is suspended, the scheduler does not run it, whether or not it is queued. It stays subscribed as usual (md 16.3).

2.29 When the suspension ends, a suspended reaction that is queued runs once, in its turn on the scheduler. A reaction that is not queued does not run (md 16.4).

2.30 A new `Suspend(TimeSpan)` ends at the later of its own end and the end of the current suspension. A suspension that has ended is forgotten (md 16.5).

2.31 `Trigger()`, `Trigger(TimeSpan)` and `Suspend(TimeSpan)` can be called from any thread, also from inside the reaction itself. On a disposed reaction they do nothing (12.6).

2.32 When a run of a reaction starts, its start time and its suspension are reset. A nested run in which the reaction re-enters itself (10.10) does not reset them; only the outermost run does. The reaction can therefore call `Trigger(TimeSpan)` or `Suspend(TimeSpan)` during its run, for its next run (md 16.9).

2.33 `Reaction.Dispose()` clears the suspension, so the run that detaches the reaction is not held back. Once the reaction is disposed, or its scheduler is shutting down, a delayed trigger or a suspension causes no run (md 16.10).

2.34 `Reaction.Execute()` overrides any timing of the reaction. The reaction runs inline at once, even when it is suspended or waiting for a future start time. The suspension and the start time it had before the inline run are cleared. A suspension or a future start time that the run itself sets stays in place for its next run (2.32). A run that was waiting, now or for a future time, is gone (3.19, md 16.11, 10.11).

2.35 `Reaction.RunAfter(TimeSpan ts = default)` and `Reaction.RunNotBefore(TimeSpan ts)` are public static methods for the running reaction. They call `Trigger(ts)` and `Suspend(ts)` on `Reaction.Current` (2.18), and do nothing when no reaction is running on the calling thread.

## 3. Schedulers

3.1 `Scheduler` is an abstract class. Every scheduler, whether supplied by the library or written by a user, derives from it. Schedulers and reactors offer a common queueing interface (12.4).
3.2 A reaction queues its runs on the scheduler of its reactor (2.10, 2.15). Queueing a run returns nothing. It never runs the reaction inline (13.5, 13.7) and raises no exception of its own (1.8). A run that is still queued when the shutdown begins does not run. After the shutdown has begun, the run is not queued, silently (11.15).
3.3 `Scheduler.Queue(Action)` queues an arbitrary action of the user, in the same order as the reaction runs. It returns nothing, never runs the action inline and raises no exception of its own (1.8). An action that is still queued when the shutdown begins does not run, and an action that arrives after the shutdown began is ignored, silently (11.15). The action is not a reaction: no reads are recorded. Every exception thrown by the action is logged (7.1).
3.4 `Scheduler` owns the timed queue of reactions and actions and implements `Queue(TimeSpan delay, Action action)` (3.23), with `Queue(Action)` calling it with no delay. A derived scheduler overrides `OnQueueModified()` to wake its loop or dispatcher, takes due items from the queue with `Dequeue(long now, out long nextDue)` (inspecting or clearing it with `QueueEmpty`, `HasQueued`, and `QueueClear`), and executes each item on its own thread through `RunObject(object)`. A derived scheduler can inspect `IsCurrentScheduler` to tell whether control flow is currently managed by this scheduler.
3.5 `Reaction.Run()` runs the lambda, during which all reads are recorded. Afterwards, the reaction is disconnected from all registers that it no longer read (7.3). An exception from the lambda is handled as in 8.1.
3.6 The scheduler of a thread is a thread-static, `Scheduler.Current`. A scheduler installs itself on its own thread (11.3). When its shutdown has finished, it removes itself from that thread, so `Scheduler.Current` is null there afterwards. Until then it stays installed, because the item that is already running still runs on it.
3.7 The loop of a scheduler created by `CreateNew` runs from its creation on (4.2, 5.2). A scheduler that attaches to an existing loop uses that loop (5.3, 6.1). When its shutdown has finished (3.8), a scheduler ends a loop it created and leaves a loop it attached to running.
3.8 `Scheduler.Shutdown()` requests the shutdown of the scheduler and returns without waiting for it to finish. It can be called from any thread, also from inside a reaction, paused or not. From the request on, queued reactions and queued actions no longer run, the item that is running at that moment finishes, and new work and new reactors are refused silently (3.2, 3.3, 2.4, 11.15). The shutdown has finished when all reactors of the scheduler that are still alive have been disposed (12.13, 11.16), so that their reactions are disconnected (2.11), and the scheduler has been removed from its thread (3.6). A second call to `Shutdown()` starts nothing new. A reaction that calls `Shutdown()` is effectively the last one run on that scheduler. The cleanup of the scheduler happens on the scheduler's own thread.
3.9 The base class `Scheduler` announces every scheduler to the static class `Reactive`. The user does not register schedulers manually.
3.10 Schedulers are not light-weight. Their lifetime is intended to be the lifetime of the application, and one scheduler may serve many reactors.
3.11 The static class `Reactive` knows all schedulers. A scheduler whose shutdown has finished is removed from that list. `Reactive.Shutdown()` requests the shutdown of every scheduler without waiting between them, and then waits until all of them have finished (11.17), except the scheduler of the calling thread, which is not waited for. It can be called from inside a reaction. The rules of `Scheduler.Shutdown()` apply to each scheduler (3.8).
3.12 Schedulers work together and never interfere with each other (11.7a). Any reactor can be given any scheduler.
3.13 `Scheduler.ForThread(Thread)` returns the scheduler of that thread, or null when it has none or its scheduler has shut down. A scheduler that has shut down is no longer kept in the list of schedulers per thread. `Scheduler.Current` is the scheduler of the calling thread (3.6). A thread has at most one scheduler, of any type. Attaching or creating a second scheduler on a thread that already has one throws `ReactiveException` (15.2), except that `AttachToCurrent` returns the scheduler of the same type that is already attached (5.3, 6.1).
3.13a `Scheduler.Default` is a public static field (initially null) that holds a fallback scheduler used when a reactor is created without a scheduler and the calling thread has no `Scheduler.Current` (2.2, 2.3). Fluorine never sets it on its own.
3.14 The scheduler of a thread is the same object for as long as the thread lives (3.13, 5.3, 6.1).

**One reaction per thread**
3.15 At most one reaction runs per thread (10.4), except an inline run inside a paused reaction (3.19).
3.16 `Reaction.Run()` on a thread where another reaction is running does not start the reaction and throws `ReactiveException` (10.4). This is a programming error in the scheduler. Everything after the throw is undefined.

**Running work and waiting**
3.17 `Scheduler.Run(Action)` runs the action on the scheduler and returns when it has run. Called on the thread of the scheduler itself, it runs the action inline. Otherwise it queues the action (3.3) and waits for it. An exception thrown by the action is rethrown to the caller and is not logged. If the scheduler finishes before the action ran, the call throws `ReactiveException` (15.2). A null action does nothing.
3.18 `Scheduler.Run<T>(Func<T>)` follows 3.17 and returns the result of the function. A null function returns `default(T)`.

3.19 `Reaction.Execute()` runs the reaction inline (10.5), on the scheduler of the reaction (2.10), and returns when the run has ended. Every scheduler provides it, only on its own logical thread and only when no reaction is recording (10.5).

3.20 `Reaction.Execute()` throws `ReactiveException` when it is called off the logical thread of the reaction's scheduler (10.6), or while a reaction is recording (10.7), unless the shutdown of the scheduler has begun (3.8). The reaction does not run (15.2).

3.21 What counts as the logical thread is decided by the scheduler of the reaction. For a scheduler bound to one thread, such as a thread, WPF or WinForms scheduler, it is that thread. For a pooled scheduler, it is the thread while it runs one of the scheduler's items.

3.22 During the inline run, `Scheduler.Current` is the scheduler of the reaction, and `Reaction.Current` is the reaction being executed. Afterwards, both are what they were before the call (10.9). The inline run starts unpaused (10.9).

3.23 `Scheduler.Queue(TimeSpan delay, Action action)` queues the action like `Queue(Action)` (3.3), with `delay` a positive time span, but the action does not run before `delay` has passed. `Reactor.Queue(TimeSpan delay, Action action)` does the same on the reactor's scheduler (2.1). An action still waiting for its delay when the shutdown begins does not run (3.3, md 16.12).

## 4. Thread and pooled schedulers

4.1 `ThreadScheduler` is the scheduler for a plain thread with its own event loop.
4.2 `ThreadScheduler.CreateNew(string name)` creates a new thread named `name`, so that logs and debuggers show which thread is which, with a scheduler and a running event loop on it (3.6). It returns the scheduler once it is created and installed on the new thread, and the loop keeps running. When the thread or its scheduler cannot be brought up, the exception is passed back unchanged to the caller of `CreateNew` and is not logged (1.8, 7.2). No scheduler remains for that thread.
4.2a `ThreadScheduler.CreateNew(string name, Action action)` is `CreateNew(name)` followed by `Run(action)` (3.17). If the action throws, the exception reaches the caller of `CreateNew`, and the scheduler stays running.
4.3 `Queue` of a `ThreadScheduler` never blocks (3.2). Its `Shutdown()` follows 3.8, and the thread ends afterwards.
4.4 `PooledScheduler` is a scheduler without a thread of its own. It runs its items one at a time on the thread pool, and each item may run on a different pool thread. It follows the same semantics as every other scheduler (section 3); while one of its items runs, it is the current scheduler of that thread. `PooledScheduler.CreateNew(string name)` creates it and returns it. At most one pooled scheduler exists at a time: creating a second one before the first has finished its shutdown throws `ReactiveException`.

## 5. WPF Dispatcher scheduler

5.1 `DispatcherScheduler` is the scheduler for a WPF `Dispatcher`.
5.2 `DispatcherScheduler.CreateNew(string name, ApartmentState? sta = null)` creates a new thread named `name`, so that logs and debuggers show which thread is which, with a scheduler and a running dispatcher on it (3.6). It returns the scheduler once it is created and installed on the new thread, and the dispatcher keeps running. The thread is a single-threaded apartment thread only when `sta` asks for it; by default it is not. `DispatcherScheduler.CreateNew(string name, Action action)` behaves as 4.2a.
5.3 `DispatcherScheduler.AttachToCurrent()` attaches a scheduler to the dispatcher of the calling thread. A thread has at most one scheduler: when one is already attached, that one is returned.
5.4 `Queue` of a `DispatcherScheduler` hands the run to the dispatcher without blocking. Its `Shutdown()` follows 3.8.

## 6. WinForms scheduler

6.1 `WinFormsScheduler` is the scheduler for the WinForms message loop of a thread. `WinFormsScheduler.AttachToCurrent()` attaches it to the `SynchronizationContext` of the calling thread, which must be the WinForms context. A thread has at most one scheduler: when one is already attached, that one is returned. When the calling thread has no WinForms context, the call throws `ReactiveException`. `WinFormsScheduler.CreateNew(string name)` behaves as `ThreadScheduler.CreateNew` (4.2), with a WinForms message loop in place of the event loop, on a single-threaded apartment thread. `WinFormsScheduler.CreateNew(string name, Action action)` behaves as 4.2a.
6.2 A `WinFormsScheduler` uses the synchronisation context that WinForms has installed on the thread.
6.3 `Queue` of a `WinFormsScheduler` never blocks (3.2). Its `Shutdown()` follows 3.8.

## 7. Logging and monitoring

7.1 "Logged" (15.1) means that the error is raised through `Reactive.UnhandledException`, a public static event of type `Action<Exception>`. When no handler is attached, a warning is written to the console. When a handler itself throws, a warning with both the original error and the handler's exception is written to the console, and the loop continues, so a faulty handler cannot stop a loop.
7.2 `ReactiveException` signals an issue with the usage of the Fluorine library. Every case is listed in section 10. It is thrown to the caller as an ordinary exception and is not logged. It derives from `Exception` and has the usual constructors: `ReactiveException()`, `ReactiveException(string message)` and `ReactiveException(string message, Exception inner)`. Every other exception, from the .NET libraries or from user code (anything the user writes with Fluorine, including an overridden `OnQueueModified()`), keeps its own type and reaches its caller, or `Reactive.UnhandledException` (7.3), as it is.
7.3 Only exceptions from user code that has no caller to receive them are logged: an unhandled exception from a reaction or from a queued action (15.1, 3.3). The action of `CreateNew` has a caller, so its exception is thrown to that caller (4.2a).

## 8. Computed values

A computed value is a register that holds the result of a function and only triggers when that result changes. Reactions that depend on a derived fact, for example whether a list is empty, then read that register instead of the list's count, and they no longer run on every change of the count.

8.1 `Reactor.Computed<T>(Register<T> register, Func<T> func, bool disposeOld = false)` adds one reaction to the reactor and returns it, as `Add` does (2.7). The reaction calls the function and writes the result into the register.
8.2 The register is an ordinary `Register<T>` owned by the caller. The write is a normal write (1.14, 3.1b), so the reactions connected to the register are triggered only when the result differs from the stored value (1.16).
8.3 As with every reaction, the first run is queued and never runs inline (2.8). Until it has run, the register keeps the value it had.
8.4 The function is the lambda of the reaction and is fixed (2.13). A null function writes `default(T)`. Another computation needs a new call to `Computed`.
8.5 An exception thrown by the function is handled as an exception of the reaction (8.1). The register is left unchanged.
8.6 When `disposeOld` is true and the value is replaced, the old value is disposed after the new value is stored and the connected reactions have been triggered, if it implements `IDisposable` (1.15).
8.7 On a disposed reactor, `Computed` creates nothing and returns null (2.9). Disposing the reaction or its reactor stops the computation, and the register keeps its last value.

## 9. Discussions

9.1 **Asynchronous code inside a reaction.** A reaction is a synchronous run (10.1). An `async` lambda runs synchronously on the caller's stack up to the first `await` that actually suspends, and then returns to its caller. Everything that executes up to that point is part of the run: its reads are recorded and its pauses apply. Everything after it is a continuation that runs later, outside the reaction, and is ordinary code: it records no reads, and its exceptions are not handled by the reaction (8.1).
This can be useful, because the reaction forms the trigger or precondition, after which the real work starts without being tied to the reaction. The consequence for the programmer is to read the registers the reaction depends on before the first `await`.
When the awaited task is already complete, the code after the `await` continues on the same stack, inside the run, so which reads are recorded can vary with timing.
After the first suspension an exception is no longer handled by the reaction. In an `async void` lambda it goes to the synchronisation context and can crash the application.
The continuation resumes on the captured synchronisation context, usually the UI thread, in a separate message dispatch. No reaction is running there, so `Reaction.Current` is null.

9.2 **Detaching the reactions of a shutdown.** Disposing a reaction normally queues a run with a null lambda, and that run detaches the reaction from its registers (2.17). During a shutdown no new runs are queued (3.2) and the queued runs no longer run (11.15), yet the shutdown disposes all reactors (3.8). This is not a contradiction. Processing has stopped, so the shutdown detaches those reactions from their registers directly, without a queued run.

9.3 **A `Dispose` that throws.** Disposing the old value of a computed value (8.6) is user code, run inside a reaction. An exception from it is handled like any other exception of a reaction (8.1), and Fluorine does nothing special about it. Whatever that `Dispose` left undone stays undone; covering for it is up to the author of the value.



## 10. Errors

10.1 This section lists every case in which Fluorine throws `ReactiveException` (7.2). Each one is an issue with the usage of the library, thrown to the caller and not logged. The list is kept up to date as cases are found, so users know which mistakes Fluorine reports back to them.

| Case | Thrown by | Rule |
|---|---|---|
| Creating a reactor when no scheduler is available (`Scheduler.Current` and `Scheduler.Default` are both null) | `Reactor()`, `Reactor(bool)` | 2.2 |
| Passing a null scheduler to a reactor when `Scheduler.Default` is null | `Reactor(Scheduler)`, `Reactor(Scheduler, bool)` | 2.3 |
| Attempting to create a second scheduler on a thread | `CreateNew`, `AttachToCurrent` of another type | 3.13 |
| Starting a reaction while another one runs on the same thread | `Reaction.Run()` | 3.16 |
| Executing a reaction inline off the logical thread of its scheduler, or while a reaction records | `Reaction.Execute()` | 3.20 |
| Running work on a scheduler that finishes before the work ran | `Scheduler.Run(Action)`, `Scheduler.Run<T>(Func<T>)` | 3.17, 3.18 |
| Attaching WinForms where there is no WinForms context | `WinFormsScheduler.AttachToCurrent()` | 6.1 |
| Diffing a collection picture against a picture of another collection | `Version.Diff(previous)` of a set, dictionary or multi-dictionary | 12.13, 12.42 |
| Apply step that does not fit the target | `Apply` of a set, dictionary or multi-dictionary | 12.16, 12.17, 12.43 |
| An `Apply` change of kind `Updated` | `Apply` of a multi-dictionary | 12.43 |


## 11. AutoNotify (WPF)

11.1 `AutoNotify` is a class that implements `INotifyPropertyChanged` and `IDisposable`. Its constructor `AutoNotify()` creates the reactor of the object on `Scheduler.Current`, falling back to `Scheduler.Default` (2.2). That reactor is created with `keepAlive: false` (2.5a), so an object nothing references any more can be collected without being disposed. An implementation may let `AutoNotify` derive from `Reactor`.
11.2 `[AutoNotify]` (`AutoNotifyAttribute`) marks a property of a class derived from `AutoNotify`. A marked property stays marked in derived classes, including overrides. A property declared with `new` hides it and is marked only if it carries `[AutoNotify]` itself.
11.3 For every marked property, one reaction is added to that reactor. It reads the getter of the property. It runs on the scheduler of the reactor (2.2, 2.3), so `PropertyChanged` is raised on the thread of that scheduler.
11.4 The first run of such a reaction is queued, so it happens after the constructor of the derived class has finished. The initial getter value is established when observation begins, no later than when the first handler attaches to `PropertyChanged`, and raises no event. Every run, including the first queued run, records its reads and compares the getter value with the previously recorded value (`Equals`). When they differ, it raises `PropertyChanged` with the name of the property. It stores the new value. A change after a handler attaches must therefore be notified even if it occurs before the first queued run.
11.5 `Dispose()` disposes the underlying reactor so the object raises no further PropetyChanged notifications.
11.6 **Setting up AutoNotify reactions on demand.**
An implementation may create the reactions of an `AutoNotify` object (11.3)
only when the first handler attaches to `PropertyChanged`, so objects that
nobody binds to cost no reactions. This must preserve notification of the
first change after a handler attaches (11.4).

## 12. Reactive collections

Enumeration order of a `ReactiveHashedSet<T>` and a `ReactiveHashedDictionary<TKey, TValue>` is not specified. Sorted collections enumerate in comparer order (12.25). Enumeration order of `ReactiveMultiDictionary<TKey, TValue>` follows 12.44.

12.1 `ReactiveSet<T>` is a reactive set and `ReactiveDictionary<TKey, TValue>` a reactive dictionary. A `ReactiveSet<T>` is either a `ReactiveHashedSet<T>`, with no order, matched by an equality comparer, or a `ReactiveSortedSet<T>`, which enumerates and diffs in comparer order (12.25). A `ReactiveDictionary<TKey, TValue>` is either a `ReactiveHashedDictionary<TKey, TValue>`, with no order, matched by an equality comparer, or a `ReactiveSortedDictionary<TKey, TValue>`, which enumerates and diffs in comparer order (12.25). A `ReactiveSet<T>` offers `Values`, `Count`, `Contains`, `Add`, `Remove`, `Clear`, `Set` and `Apply`. A `ReactiveDictionary<TKey, TValue>` offers `Entries`, `Count`, `Keys`, `Values`, `ContainsKey`, `TryGetValue`, an indexer, `Add`, `SetValue`, `Remove`, `Clear` and `Apply`. A set's `Values` returns a `SetVersion<T>`, a dictionary's `Entries` a `DictionaryVersion<TKey, TValue>`: an immutable picture of the current contents. Each collection's picture is its own `Version`. Reading and writing a collection can be done from any thread, and creating one needs no scheduler (1.13). A `ReactiveMultiDictionary<TKey, TValue>` keeps a set of values for each key (12.38). `ReactiveSet<T>`, `ReactiveDictionary<TKey, TValue>` and `ReactiveMultiDictionary<TKey, TValue>` derive from `Register`.
12.2 Elements of a `ReactiveHashedSet<T>` and keys of a `ReactiveHashedDictionary<TKey, TValue>` are matched with the comparer of the collection (`Comparer`), using its `Equals` and `GetHashCode`. A hash code must stay stable while its element or key is present. Dictionary values are compared as register values (1.16, 1.17).
12.3 A set accepts null as an element. A dictionary accepts null as a value; a null key throws `ArgumentNullException`, on the dictionary and on a `Version`.

**Writing**
12.4 `ReactiveSet<T>` offers `bool Add(T)`, `bool Remove(T)`, `Clear()` and `bool Set(IEnumerable<T>)`. `Add` returns false when the element is present, and `Remove` returns false when it is absent. `Set` makes the contents equal to the given elements, keeping the stored instance of an element already present, and publishes one `Version` (12.7). It returns true when the contents changed. It records no read. It triggers whole-collection reads (12.10) once and presence reads (12.8) only for elements added or removed. A null sequence throws `ArgumentNullException`.
12.5 `ReactiveDictionary<TKey, TValue>` offers `bool Add(key, value)`, `bool SetValue(key, value)`, `bool SetValue(key, value, out oldValue)`, an indexer setter, `bool Remove(key)` and `Clear()`. `Add` returns false when the key is present and leaves its value as it is. `Remove` returns false when the key is absent. `SetValue` and the indexer setter add or replace; `SetValue` returns true when the contents changed. `oldValue` is the stored value, or `default(TValue)` when the key was absent, and is read without recording (1.15).
12.6 A write that leaves the contents unchanged stores nothing, publishes no new `Version` and triggers nothing. Replacing a value keeps the stored key instance.
12.7 A write that changes the contents publishes a new `Version` atomically: a reader sees the picture before or after the write (13.1).
12.16 `ReactiveSet<T>` offers `bool Apply(IEnumerable<SetChange<T>>)`, which executes the given changes, such as a `Diff` (12.13), as a recipe: `Added` runs `Add`, `Removed` runs `Remove`, and `Updated` stores the given `Item` in place of the stored instance. Each step uses the comparer of this set, whatever set the changes came from. The `Removed` steps run first, then the `Added` steps, then the `Updated` steps, each on the contents left by the steps before it. A `Removed` or `Updated` of an absent element, or an `Added` of a present element, throws `ReactiveException` and leaves the set unchanged. `Apply` publishes one `Version` (12.7) and returns true when the contents changed. It records no read. It triggers whole-collection reads (12.10) once and presence reads (12.8) only for elements added or removed. A null sequence throws `ArgumentNullException`.
12.17 `ReactiveDictionary<TKey, TValue>` offers `bool Apply(IEnumerable<DictChange<TKey, TValue>>)`, which executes the given changes as a recipe in the same way as 12.16: `Added` runs `Add`, `Removed` runs `Remove`, and `Updated` stores the given `Value`. A `Removed` or `Updated` of an absent key, or an `Added` of a present key, throws `ReactiveException` and leaves the dictionary unchanged. `Apply` publishes one `Version` (12.7) and returns true when the contents changed. It records no read. It triggers whole-collection reads (12.10) once, presence reads (12.8) for keys added or removed, and value reads (12.9) for keys added, removed or changed. A null sequence or a null key throws `ArgumentNullException`.

**Reading and dependencies**
12.8 `Contains(item)` and `ContainsKey(key)` record a read on the presence of that one element or key, also when it is absent. Adding or removing it, including through `Clear`, triggers the reaction. Other elements or keys, and replacing a value, do not.
12.9 `TryGetValue(key, out value)` and the dictionary indexer getter record a read on the value of that key. Adding or removing the key, or changing its value, triggers the reaction. Other keys do not. The indexer getter throws `KeyNotFoundException` for an absent key after recording the read.
12.10 A set's `Values`, a dictionary's `Entries`, and `Count` record a read on the whole collection. Every write that changes the contents triggers the reaction.
12.11 Reads on a `Version` record nothing.

**Versions**
12.12 A `SetVersion<T>` is an `IReadOnlyCollection<T>`: it offers `Count`, `Contains`, enumeration and `Diff(previous)`. A `DictionaryVersion<TKey, TValue>` is an `IReadOnlyDictionary<TKey, TValue>`: it offers `Count`, `ContainsKey`, `TryGetValue`, an indexer, `Keys`, `Values`, enumeration and `Diff(previous)`. The indexer of a picture throws `KeyNotFoundException` for an absent key.
12.13 `Diff(previous)` returns the net changes from `previous` to this version: an array of `SetChange<T>` for a set, of `DictChange<TKey,TValue>` for a dictionary. `previous` must be a picture of the same collection; a picture of another collection throws `ReactiveException`. A null `previous` counts as empty. `Kind` is a `ChangeKind`: `Added`, `Removed` or `Updated`. For a set, a change is `Added` or `Removed` with its `Item`, or `Updated` when both versions hold the element as different instances of a reference type; `Item` is then the instance in this version and `Previous` the one in `previous`. `Previous` is `default(T)` for `Added` and `Removed`. For a dictionary, a change is `Added`, `Removed` or `Updated` with `Key`, `Value` and `PreviousValue`. `Value` is the new value (`Added`, `Updated`) or the value that left (`Removed`). `PreviousValue` is the replaced value for `Updated` and `default(TValue)` otherwise. `Diff` changes neither version.
12.15 A `Version` keeps no older version alive.

**Construction**
12.23 A `ReactiveSet<T>` is created with `ReactiveSet<T>.Create`. `Create(IEqualityComparer<T>)` returns a `ReactiveHashedSet<T>` with that comparer. `Create(IComparer<T>)` returns a `ReactiveSortedSet<T>` with that comparer. `Create(bool preferSorting = false)` returns a `ReactiveSortedSet<T>` when `preferSorting` is true and `T` is comparable, and a `ReactiveHashedSet<T>` otherwise. A `ReactiveDictionary<TKey, TValue>` is created with `ReactiveDictionary<TKey, TValue>.Create`. `Create(IEqualityComparer<TKey>)` returns a `ReactiveHashedDictionary<TKey, TValue>` with that comparer. `Create(IComparer<TKey>)` returns a `ReactiveSortedDictionary<TKey, TValue>` with that comparer. `Create(bool preferSorting = false)` returns a `ReactiveSortedDictionary<TKey, TValue>` when `preferSorting` is true and `TKey` is comparable, and a `ReactiveHashedDictionary<TKey, TValue>` otherwise. `preferSorting` is a preference, and a `ReactiveSet<T>` or a `ReactiveDictionary<TKey, TValue>` promises no order. A type is comparable when it implements `IComparable<T>` or `IComparable`, is an enum, or is a `Nullable` of such a type.

**Sorted collections**
12.24 A `ReactiveSortedSet<T>` is a `ReactiveSet<T>` whose membership uses an `IComparer<T>` (12.23). A `ReactiveSortedDictionary<TKey, TValue>` is a `ReactiveDictionary<TKey, TValue>` whose keys use an `IComparer<TKey>` (12.23). Ordering replaces `Equals` and `GetHashCode`. A comparison result must stay stable while the element or key is present. A null comparer means `Comparer<T>.Default` or `Comparer<TKey>.Default`.
12.25 Enumeration of a sorted collection, of its `Version`, and of a sorted dictionary's `Keys` and `Values`, yields items in comparer order. `Diff` yields its changes in that same order.
12.26 Null elements, values and keys are handled as in 12.3; a sorted set accepts a null element only when its comparer accepts it.
12.27 `Add` on a sorted set leaves the stored instance in place when the comparer reports zero. `Diff` reports `Updated` when two pictures hold different instances of a reference type at the same position (12.13).

**Sequences**
12.28 `ReactiveArray<T>` is a fixed-length sequence. It derives from `Register`. `Value` returns a `Version`, an immutable picture. Reading and writing can be done from any thread, and creating one needs no scheduler (1.13). The length is fixed by the constructor. An index is a slot: writing one index does not move another. Element values are compared as register values (1.16, 1.17). `ReactiveArray(int length)` fills that many slots with `default(T)`. A negative length throws `ArgumentOutOfRangeException`. `ReactiveArray(IEnumerable<T>)` stores that sequence in order and takes its length. A null sequence throws `ArgumentNullException`. Construction triggers nothing. `Length` and `Count` are the same number.
12.29 The indexer getter records a read on the value at that index. Changing that slot triggers the reaction. Another slot does not. An index outside `0 .. Length - 1` throws `ArgumentOutOfRangeException` and records nothing. The setter and `SetValue` replace that slot. `SetValue` returns true when the picture changed. `oldValue` is the stored value and is read without recording (1.15). An equal write stores nothing, publishes no new `Version` and triggers nothing, and the stored instance stays. An out-of-range write throws and publishes nothing. If equality throws, `oldValue` is the stored value, nothing is stored and nothing is triggered (1.17).
12.30 `Value`, `Count`, `Length` and enumeration record a read on the whole array. Every write that changes the picture triggers the reaction. A `Version` offers `Count`, the indexer and `Diff(previous)`. Reads on a version record nothing. The indexer throws `ArgumentOutOfRangeException` outside the picture. Enumeration is index order. `Diff` follows 12.13's picture rule, by index: `Updated` where both pictures have the index and the values differ, `Added` for an index past the older length, and `Removed` for an index past the newer length. Changes are in index order. `Value` is the new value, or the value that left for `Removed`. `Previous` is the replaced value for `Updated` and `default(T)` otherwise. A null previous picture counts as empty. `Diff` changes neither version. A version keeps no older version alive (12.15). Unchanged blocks are shared, and `Diff` skips a block both pictures still point at.
12.31 `ReactiveList<T>` is a variable-length sequence with the same picture, thread and version rules as 12.28–12.30. `Add` appends. `Insert(index, item)` inserts at that index and shifts later positions; the index may be `Count`. `RemoveAt` deletes the element at that index and shifts later positions. `Remove(item)` deletes the first element that `object.Equals` accepts and returns false when there is none. `Clear` drops every element; a second `Clear` on an empty list triggers nothing. An index below zero, or past the end for a write, throws `ArgumentOutOfRangeException` and records nothing. The indexer getter records a read on that position and then, when the position is past the end, throws. A later write triggers it when the value at that position appears or changes.
12.32 A position watch follows the index, not the element that moved. `Insert` or `RemoveAt` triggers a watched index at or after the edit when the value now at that index differs, including when the position becomes present or absent. Earlier indexes are not triggered. An equal value left in place by the shift is not triggered. `Value`, `Count`, `IndexOf` and enumeration record a read on the whole list, so any picture change triggers them. `IndexOf` returns the first matching index, or `-1`.
12.33 `Contains(item)` records a read on whether that value occurs at least once. It triggers when the number of `object.Equals` matches goes from zero to one or from one to zero, including through `Clear`. A further copy, or removing one copy while another remains, does not. Replacing a slot triggers presence only for a value whose count crosses that boundary. Presence uses `object.Equals`. `GetHashCode` must agree with that equality and stay stable while the value is present. A null element is allowed when `T` allows it. `Diff` of a list is the index picture of 12.30, so an insert in the middle is `Updated` at the shifted indexes and `Added` at the new tail, not a single insertion. The same net picture is what a coalesced run observes.

**Queues**
12.34 `ReactiveQueue<T>` is a double-ended queue, used first-in, first-out by default. It derives from `Register`. `PushBack` adds at the tail and `PushFront` adds at the head. `PopFront` and `TryPopFront` take from the head, and `PopBack` and `TryPopBack` take from the tail. `Count` is the number of elements, and `Clear` removes them all. Reading and writing can be done from any thread, and creating one needs no scheduler (1.13). It has a parameterless constructor and one taking initial contents; null initial contents throw `ArgumentNullException`, and construction triggers nothing.
12.35 `PopFront` and `TryPopFront` record a read on whether a new element is available at the head, also when the queue is empty. `PopBack` and `TryPopBack` record the same read at the tail. `TryPopFront` and `TryPopBack` return false on an empty queue. `PopFront` and `PopBack` on an empty queue throw `InvalidOperationException` after recording the read. `Count` records a read on the number of elements. `PushBack`, `PushFront` and `Clear` record nothing.
12.36 A reaction that read an end of the empty queue is triggered when an element is added, at either end. A pop triggers the reads at its own end. Every write that changes the number of elements triggers `Count`; `Clear` on an empty queue triggers nothing. A reaction that pops one element per run therefore takes buffered elements one per run and runs once more after the last, when its pop finds the queue empty. A reaction that drains the queue in one run gets one follow-up run, which finds it empty.
12.37 Each element is taken by exactly one pop, at either end, from a reaction or from outside one. Pushes from one thread keep their order. Which of several popping reactions takes which element is not specified.

**Multi-dictionaries**
12.38 `ReactiveMultiDictionary<TKey, TValue>` keeps a set of values for each key. A key with one of its values is a pair; a pair is present or absent. A key is present while at least one value is stored under it, and leaves with its last value. Reading and writing can be done from any thread, and creating one needs no scheduler (1.13). It offers `Entries`, `Keys`, `Count`, `KeyCount`, `ContainsKey`, `TryGetValues`, `Contains`, `Add`, `Remove`, `Clear`, `Set`, `Apply` and enumeration of its pairs.
12.39 A `ReactiveMultiDictionary<TKey, TValue>` is created with `ReactiveMultiDictionary<TKey, TValue>.Create`. The keys, and the values, can each be unordered or ordered. `Create(IEqualityComparer<TKey>, IEqualityComparer<TValue>)` makes both sides unordered, with those comparers. `Create(IEqualityComparer<TKey>, IComparer<TValue>)` makes the keys unordered and the values ordered. `Create(IComparer<TKey>, IEqualityComparer<TValue>)` makes the keys ordered and the values unordered. `Create(IComparer<TKey>, IComparer<TValue>)` makes both sides ordered. `Create(bool preferSortedKeys = false, bool preferSortedValues = false)` makes a side ordered when that preference is true and the type of that side is comparable (12.23), and unordered otherwise. `preferSortedKeys` and `preferSortedValues` are preferences. An unordered side is matched with an `IEqualityComparer` (12.2). An ordered side is matched and enumerated with an `IComparer` (12.24). A hash code or a comparison result must stay stable while that key or value is present. `KeysSorted` is true when the keys are ordered, and `ValuesSorted` when the values are.
12.40 A null key throws `ArgumentNullException`, on the multi-dictionary and in `Set` and `Apply`. A value may be null when the comparer of its side accepts it (12.26). An equal key or value that is added again leaves the stored instance in place (12.6, 12.27).

**Pictures**
12.41 `Entries` returns a `MultiDictVersion<TKey, TValue>`, the picture of the current pairs. It offers `Count`, the number of pairs, `KeyCount`, `Keys`, `ContainsKey`, `Contains(key, value)`, `TryGetValues`, which gives the values of a key as a `SetVersion<TValue>`, enumeration of the pairs, and `Diff(previous)`. Reads on a picture record nothing (12.11), and a picture keeps no older picture alive (12.15).
12.42 `Diff(previous)` returns the net pair changes from `previous` to this picture as an array of `MultiDictChange<TKey, TValue>`, each with `Kind`, `Key` and `Value`. `Kind` is `Added` or `Removed`. A pair present in both pictures is no change. When a key holds an equal value as a different instance of a reference type, the old instance is `Removed` and the new one `Added`. `previous` must be a picture of the same multi-dictionary; a picture of another multi-dictionary throws `ReactiveException`. A null `previous` counts as empty. `Diff` changes neither picture.

**Writing**
12.43 `bool Add(key, value)` returns false when the pair is present. `bool Remove(key, value)` returns false when the pair is absent. `bool Remove(key)` removes the key with all its values and returns false when the key is absent. `Clear()` removes everything. `bool Set(IEnumerable<KeyValuePair<TKey, TValue>>)` makes the pairs equal to the given pairs, keeping the stored instance of every pair already present. `bool Apply(IEnumerable<MultiDictChange<TKey, TValue>>)` executes the given changes, such as a `Diff` (12.42), as a recipe with the comparers of this multi-dictionary: `Added` adds the pair and `Removed` removes it. The `Removed` steps run first, then the `Added` steps, each on the contents left by the steps before it. A `Removed` of an absent pair, an `Added` of a present pair, or a change of kind `Updated`, throws `ReactiveException` and leaves the multi-dictionary unchanged. A write that changes the contents publishes one picture (12.7) and returns true; one that changes nothing publishes nothing, triggers nothing and returns false (12.6). Writes record no read. `Set` and `Apply` trigger whole-collection reads (12.10) once, presence reads for keys added or removed, and group reads for keys whose values changed. A null sequence throws `ArgumentNullException`.

**Reading and dependencies**
12.44 `ContainsKey(key)` records a read on the presence of that key (12.8), also when it is absent. `TryGetValues(key, out values)` and `Contains(key, value)` record a read on the whole group of that key, also when the key is absent: adding or removing the key, or any change to its values, triggers the reaction, including a change to a value other than the one `Contains` asked about. `Entries`, `Keys`, `Count`, `KeyCount` and enumeration record a read on the multi-dictionary itself (12.10). `Count` is the number of pairs and `KeyCount` the number of keys.
Enumeration of the multi-dictionary and of a picture yields the pairs key by key. When the keys are ordered, they come in key order; when the values are ordered, the values of a key come in value order; `Diff` follows the same order (12.25).
12.45 `Entries` returns the same picture object until the contents change.
