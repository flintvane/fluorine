[← Reactors and lifetimes](reactors.md) · [Topics](../index.md) · [Threads and consistency →](threads-and-consistency.md)

# 8. Schedulers

A scheduler runs reactions, one at a time, on a thread of its own or on the thread pool. Schedulers are long-lived: typically one per loop thread, for the life of the application (cs 3.10).

## The four schedulers

| Scheduler | For | How you get one |
|---|---|---|
| `ThreadScheduler` | a dedicated thread with its own loop | `ThreadScheduler.CreateNew(name)` |
| `PooledScheduler` | the .NET thread pool, without a thread of its own | `PooledScheduler.CreateNew(name)` |
| `DispatcherScheduler` | a WPF `Dispatcher` | `DispatcherScheduler.AttachToCurrent()` or `DispatcherScheduler.CreateNew(name)` |
| `WinFormsScheduler` | the WinForms message loop | `WinFormsScheduler.AttachToCurrent()` or `WinFormsScheduler.CreateNew(name)` |

All derive from the abstract class `Scheduler` (cs 3.1). `ThreadScheduler` and `PooledScheduler` are in the `Fluorine` project. `DispatcherScheduler` is in `Fluorine.Wpf`. `WinFormsScheduler` is in `Fluorine.WinForms`. The namespace is `Fluorine` in each assembly.

### A loop thread

```csharp
ThreadScheduler io = ThreadScheduler.CreateNew("io");
var ioReactor = io.Run(() => new Reactor());   // created on the new thread, where Scheduler.Current is io
```

`CreateNew` starts a thread with the given name, so logs and debuggers show which thread is which, and installs the scheduler there. It returns the scheduler once it is installed on the new thread, and the loop keeps running (cs 4.2, 5.2). The name must be non-empty; a null or empty name throws `ArgumentException` and creates no thread. When the thread or its scheduler cannot be brought up, for example because the platform refuses a dispatcher, the platform exception comes back to you unchanged and unlogged, and no scheduler remains for that thread (cs 4.2, §1.8).

`CreateNew(name, action)` is `CreateNew(name)` followed by `Run(action)`. If the action throws, the exception reaches the caller of `CreateNew` and is not logged; the scheduler stays running (cs 4.2a).

### The thread pool

```csharp
var pool = PooledScheduler.CreateNew("work");
var reactor = new Reactor(pool);
reactor.Add(() => Console.WriteLine(total.Value));
```

`PooledScheduler` is a scheduler without a thread of its own. It runs its items one at a time on the .NET thread pool, and each item may run on a different pool thread (cs 4.4). It follows the same rules as every other scheduler.

- While one of its items runs, it is `Scheduler.Current` of the thread that runs it. `new Reactor()` there, or `AddReactiveMethods`, uses it.
- At most one pooled scheduler exists at a time. Creating a second one before the first has finished its shutdown throws `ReactiveException`.
- A null or empty name throws `ArgumentException`.
- `Name` holds the name given to `CreateNew`, and `ToString()` returns it.
- An item that waits, for example with `Run` on another scheduler, holds a pool thread while it waits.
- `Shutdown()` works as for every other scheduler ([Shutting down](shutdown.md)): items still queued do not run, the running item finishes, and the reactors are disposed afterwards.

### WPF

```csharp
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherScheduler.AttachToCurrent();
    }
}
```

`AttachToCurrent` attaches a scheduler to the calling thread's dispatcher; calling it again returns the same scheduler (cs 5.3). `DispatcherScheduler.CreateNew(name, sta)` starts a new dispatcher thread, like `ThreadScheduler.CreateNew` (cs 5.2). The thread is a single-threaded apartment thread only when `sta` asks for it. Windows need one, so a thread that hosts windows is created with `DispatcherScheduler.CreateNew("ui", ApartmentState.STA)`. To notify WPF bindings, derive the model from `AutoNotify` ([AutoNotify](autonotify.md)).

### WinForms

```csharp
// After the message loop has started, for example in OnLoad:
WinFormsScheduler.AttachToCurrent();
```

The calling thread must have the WinForms `SynchronizationContext`; otherwise the call throws `ReactiveException` (cs 6.1). That context is installed when the message loop starts, not when a form or control is constructed. `Application.Run(new Form())` constructs the form first, so attach in `OnLoad` (or after `Application.Run` has begun), as [PersonEditor](person-editor.md) does. `WinFormsScheduler.CreateNew(name)` behaves as `ThreadScheduler.CreateNew` (cs 4.2, 6.1), with a WinForms message loop in place of the event loop, on a single-threaded apartment thread. When shutdown has finished, a scheduler ends a loop it created and leaves a loop it attached to running (cs 3.7). To bind text, visibility and enabled state, use `FormsReactor` ([Binding a model to WinForms](winforms-binding.md)).

## Finding the scheduler of a thread

- `Scheduler.Current`: the scheduler of the calling thread, or `null` (cs 3.6).
- `Scheduler.ForThread(thread)`: the scheduler of another thread, or `null` (cs 3.13).

A thread has at most one scheduler, of any type, and it stays the same object for the life of the thread (cs 3.13, 3.14). Creating or attaching a second scheduler on a thread that has one throws `ReactiveException`; `AttachToCurrent()` of the same type returns the existing one.

## Queueing your own work

```csharp
io.Queue(() => File.WriteAllText(path, text.Value));
```

`Scheduler.Queue(Action)` runs the action on the loop, in order with the reaction runs (cs 3.3). It never runs inline and raises no exception of its own (§1.8). The action is not a reaction, so its reads subscribe nothing; an exception from it is logged. `Reactor.Queue(Action)` does the same through a reactor. Work that is still queued when a shutdown is requested does not run ([Shutting down](shutdown.md)).

## Running work and waiting for it

```csharp
io.Run(() => File.WriteAllText(path, text.Value));   // returns when the file is written
var person = wpf.Run(() => new Person());             // returns what the function returned
```

`Scheduler.Run(Action)` runs the action on the scheduler and returns when it has run (cs 3.17). On the scheduler's own thread it runs the action inline. From any other thread it queues the action, in order with the other work, and waits for it. The action is not a reaction, so its reads subscribe nothing.

- An exception thrown by the action is thrown again in the caller. It is not logged.
- If the scheduler finishes before the action ran, `Run` throws `ReactiveException`.
- A null action does nothing.

`Scheduler.Run<T>(Func<T>)` does the same and returns the result of the function. A null function returns `default(T)` (cs 3.18).

## Schedulers side by side

Schedulers never block or delay each other (§11.7a). Any reactor can use any scheduler (cs 3.12), so a background reactor can compute and a UI reactor can display:

```csharp
var compute = new Reactor(io);
var ui      = new Reactor();      // on the UI thread

compute.Add(() => result.Value = Expensive(input.Value));
ui.Add(() => resultLabel.Text = result.Value);
```

## Writing your own scheduler

`Scheduler` is abstract and can be derived from (cs 3.1). A custom scheduler:

- is constructed on the thread it owns: the protected constructor installs it there, so `Scheduler.Current` and `Scheduler.ForThread` find it;
- implements `public abstract void Queue(Action action)`, which places the work in the queue of its loop and never runs it inline. `Queue(Reaction)` hands its work to it;
- takes part in shutdown by overriding `Shutdown()`: it calls `RequestShutdown()`, which returns true for the first request, wakes its loop, and calls `CompleteShutdown()` on its own thread once the running item has returned. `IsFinishing` is true from the request on, `IsOwnerThread` tells whether the caller is the thread of the scheduler, and the loop takes no queued item once `IsFinishing` is true ([Shutting down](shutdown.md));
- runs the items from its loop through `RunWhenNotShuttingDown(Action)`, which skips an item after the request and logs the exception of an item that throws.

The scheduler runs a reaction through the protected `Run(Reaction)` of the base class, synchronously, on its own thread (cs 3.4). `Queue(Reaction)` passes exactly that call to `Queue(Action)`. The loop of a scheduler created by `CreateNew` runs from its creation on. A scheduler that attaches to an existing loop uses that loop. When its shutdown has finished, a scheduler ends a loop it created and leaves a loop it attached to running (cs 3.7). `ThreadScheduler` in the source is a compact example of all of these.

---

*Spec references: §11.1-11.4, §11.7a; cs 3, 4, 5, 6. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Reactors and lifetimes](reactors.md) · [Topics](../index.md) · [Threads and consistency →](threads-and-consistency.md)
