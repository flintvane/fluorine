[← Reactors and lifetimes](reactors.md) · [Topics](../index.md) · [Threads and consistency →](threads-and-consistency.md)

# 8. Schedulers

A scheduler runs reactions, one at a time, on a thread of its own or on the thread pool. Schedulers are long-lived: typically one per loop thread, for the life of the application.

## The four schedulers

| Scheduler | For | How you get one |
|---|---|---|
| `ThreadScheduler` | a dedicated thread with its own loop | `ThreadScheduler.CreateNew(name)` |
| `PooledScheduler` | the .NET thread pool, without a thread of its own | `PooledScheduler.CreateNew(name)` |
| `DispatcherScheduler` | a WPF `Dispatcher` | `DispatcherScheduler.AttachToCurrent()` or `DispatcherScheduler.CreateNew(name)` |
| `WinFormsScheduler` | the WinForms message loop | `WinFormsScheduler.AttachToCurrent()` or `WinFormsScheduler.CreateNew(name)` |

All derive from the abstract class `Scheduler`. `ThreadScheduler` and `PooledScheduler` are in the `Fluorine` project. `DispatcherScheduler` is in `Fluorine.Wpf`. `WinFormsScheduler` is in `Fluorine.WinForms`. The namespace is `Fluorine` in each assembly.

### A loop thread

```csharp
ThreadScheduler io = ThreadScheduler.CreateNew("io");
var ioReactor = io.Run(() => new Reactor());   // created on the new thread, where Scheduler.Current is io
```

`CreateNew` starts a thread with the given name, so logs and debuggers show which thread is which, and installs the scheduler there. It returns the scheduler once it is installed on the new thread, and the loop keeps running. The name must be non-empty; a null or empty name throws `ArgumentException` and creates no thread. When the thread or its scheduler cannot be brought up, for example because the platform refuses a dispatcher, the platform exception comes back to you unchanged and unlogged, and no scheduler remains for that thread.

`CreateNew(name, action)` is `CreateNew(name)` followed by `Run(action)`. If the action throws, the exception reaches the caller of `CreateNew` and is not logged; the scheduler stays running.

### The thread pool

```csharp
var pool = PooledScheduler.CreateNew("work");
var reactor = new Reactor(pool);
reactor.Add(() => Console.WriteLine(total.Value));
```

`PooledScheduler` is a scheduler without a thread of its own. It runs its items one at a time on the .NET thread pool, and each item may run on a different pool thread. It follows the same rules as every other scheduler, timed runs included ([Timed runs](timed-runs.md)). A delayed item waits on a `Timer`, so no pool thread is held while it waits.

- While one of its items runs, it is `Scheduler.Current` of the thread that runs it. `new Reactor()` there, or `AddReactiveMethods`, uses it.
- At most one pooled scheduler exists at a time. Creating a second one before the first has finished its shutdown throws `ReactiveException`.
- A null or empty name throws `ArgumentException`.
- `Name` holds the name given to `CreateNew`, and `ToString()` returns it.
- An item that waits, for example with `Run` on another scheduler, holds a pool thread while it waits.
- `Shutdown()` works as for every other scheduler ([Shutting down](shutdown.md)): items still queued do not run, the running item finishes, and the reactors are disposed afterwards.

### WPF and WinForms

[The WPF scheduler](wpf-scheduler.md) explains `DispatcherScheduler`. [The WinForms scheduler](winforms-scheduler.md) explains `WinFormsScheduler`.

## Finding the scheduler of a thread

- `Scheduler.Current`: the scheduler of the calling thread, or `null`.
- `Scheduler.ForThread(thread)`: the scheduler of another thread, or `null`.
- `Scheduler.Default`: the scheduler a reactor uses when it is given none. It starts as `null`.

A thread has at most one scheduler, of any type, and it stays the same object for the life of the thread. Creating or attaching a second scheduler on a thread that has one throws `ReactiveException`; `AttachToCurrent()` of the same type returns the existing one.

## The default scheduler

A reactor uses the scheduler passed to its constructor, or `Scheduler.Current` for a constructor without a scheduler. When that scheduler is `null`, the reactor uses `Scheduler.Default` instead, and throws `ReactiveException` only when both are `null`. The same holds for `AutoNotify` and `FormsReactor`.

Set `Scheduler.Default` when reactors are created where the thread has no scheduler of its own. In Blazor, for example, component code runs outside the scheduler's items, so `Scheduler.Current` is `null` there. Setting `Scheduler.Default` to the application's scheduler lets models and components create reactors and `AutoNotify` objects without passing the scheduler around:

```csharp
builder.Services.AddFluorine();
var host = builder.Build();
Scheduler.Default = host.Services.GetRequiredService<Scheduler>();
```

## Queueing your own work

```csharp
io.Queue(() => File.WriteAllText(path, text.Value));
```

`Scheduler.Queue(Action)` runs the action on the loop, in order with the reaction runs. It never runs inline and raises no exception of its own. The action is not a reaction, so its reads subscribe nothing; an exception from it is logged. `Reactor.Queue(Action)` does the same through a reactor. Work that is still queued when a shutdown is requested does not run ([Shutting down](shutdown.md)).

`Scheduler.Queue(TimeSpan delay, Action action)` and `Reactor.Queue(TimeSpan delay, Action action)` queue an action that does not run before the delay has passed. This is described in [Timed runs](timed-runs.md).

`Scheduler.Run(Action)` and `Scheduler.Run<T>(Func<T>)` run work on the scheduler and wait for it; they are described in [Synchronous calls](synchronous-calls.md).

## Schedulers side by side

Schedulers never block or delay each other. Any reactor can use any scheduler, so a background reactor can compute and a UI reactor can display:

```csharp
var compute = new Reactor(io);
var ui      = new Reactor();      // on the UI thread

compute.Add(() => result.Value = Expensive(input.Value));
ui.Add(() => resultLabel.Text = result.Value);
```

## Writing your own scheduler

`Scheduler` is abstract and can be derived from. The base class keeps the queue, with the due times of delayed and suspended items, so a custom scheduler honours timed runs like the built-in ones ([Timed runs](timed-runs.md)). A custom scheduler:

- is constructed on the thread it owns: the protected constructor installs it there, so `Scheduler.Current` and `Scheduler.ForThread` find it;
- overrides `protected virtual void OnQueueModified()`, which the base class calls, under `lock (this)`, whenever the queue changes: an item was added, a reaction moved to another due time, or a reaction was removed. The override wakes or posts its loop, so the loop looks at the queue again;
- takes items from the queue in its loop, under `lock (this)`. `protected object Dequeue(long now, out long nextDue)` removes and returns the earliest item when it is due at `now` (usually `Scheduler.Now`): a `Reaction` or an `Action`. When nothing is due it returns null, and `nextDue` is the due time of the earliest item, or `long.MaxValue` when the queue is empty, so the loop can wait until then. `QueueEmpty` is true when nothing is queued, and `HasQueued(out long due)` tells whether anything is queued and gives the due time of the earliest item;
- takes part in shutdown by overriding `protected abstract void InitiateShutdown()`. `Shutdown()` is not virtual: the first call marks the shutdown as requested and calls `InitiateShutdown()` once, under `lock (this)`, on the thread that made the request, and a later call does nothing. The override wakes or posts its loop, so that the loop calls the protected `FinishShutdown()` on the scheduler's own thread once the running item has returned. `InitiateShutdown()` runs while `lock (this)` is held, so it only signals or posts and never waits. `IsFinishing` is true from the request on, `IsCurrentScheduler` tells whether the caller is running this scheduler's work, and the loop takes no queued item once `IsFinishing` is true ([Shutting down](shutdown.md)). `FinishShutdown()` empties the queue, disposes the reactors that are still alive, removes the scheduler from its thread and releases everything that waits for the end.

The scheduler runs each item it took through the protected `RunObject(object)` of the base class, synchronously, on its own thread, outside the lock. A reaction runs with its reads recorded, an action runs with its exception logged, and null does nothing. The loop of a scheduler created by `CreateNew` runs from its creation on. A scheduler that attaches to an existing loop uses that loop. When its shutdown has finished, a scheduler ends a loop it created and leaves a loop it attached to running. `ThreadScheduler` in the source is a compact example of all of these.

[← Reactors and lifetimes](reactors.md) · [Topics](../index.md) · [Threads and consistency →](threads-and-consistency.md)
