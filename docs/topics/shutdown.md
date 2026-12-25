[← Errors and logging](errors-and-logging.md) · [Topics](../index.md) · [Async code inside a reaction →](async.md)

# 15. Shutting down

A shutdown is a request. The scheduler stops processing, lets the item that is running finish, disposes the reactors that are still alive, and leaves its thread.

## One scheduler

```csharp
io.Shutdown();
```

`Scheduler.Shutdown()` returns at once and does not wait. From the request on:

1. queued reactions and queued actions no longer run;
2. the item that is running at that moment finishes;
3. new work and new reactors are refused silently;
4. the reactors of the scheduler that are still alive are disposed, which disconnects their reactions from their registers, and the scheduler is removed from its thread. That is the end of the shutdown.

The cleanup happens on the scheduler's own thread, once the running item has returned. `Shutdown()` can be called from any thread, also from inside a reaction. That reaction is then the last one the scheduler runs. A second call starts nothing new.

A `ThreadScheduler` thread ends after its shutdown. A scheduler created with `CreateNew` ends its loop; one attached with `AttachToCurrent` leaves the application's loop running.

## Do the work first

Work that is still queued when the shutdown is requested does not run, including actions and reactions that are waiting for a delay or a suspension to end ([Timed runs](timed-runs.md)). Work that must happen is therefore done before the request. `Scheduler.Run` waits for it ([Synchronous calls](synchronous-calls.md)):

```csharp
io.Run(() => File.WriteAllText(path, text.Value));   // returns when the file is written
io.Run(() => { });                                   // returns when everything queued before has run
io.Shutdown();
```

`Run` queues behind the work that is already waiting, so an empty action returns when that work has run. If the scheduler finishes before the action ran, `Run` throws `ReactiveException`.

## Every scheduler at once

```csharp
Reactive.Shutdown();
```

`Reactive.Shutdown()` requests the shutdown of every scheduler, all at once, and then waits until all of them have finished. The scheduler of the calling thread is not waited for. It can be called from inside a reaction. This is the call for the end of an application:

```csharp
protected override void OnExit(ExitEventArgs e)   // WPF App
{
    Reactive.Shutdown();
    base.OnExit(e);
}
```

A `DispatcherScheduler` ([The WPF scheduler](wpf-scheduler.md)) attached with `AttachToCurrent()` leaves the dispatcher running after its shutdown; the application ends it as usual. One created with `DispatcherScheduler.CreateNew` ends its dispatcher thread.

## After a shutdown

- `Scheduler.Current` is `null` on that thread once the shutdown has finished. Until then it stays installed, because the running item still runs on it.
- Work offered to the scheduler is dropped silently.
- A reactor created on it behaves as disposed: `Add` returns `null`.

## Shutdown from inside a reaction

A reaction can call `Scheduler.Shutdown()` or `Reactive.Shutdown()`. It finishes its run; the scheduler then runs nothing more. For a scheduler attached to a UI loop, the reactors are disposed after that reaction has returned.

[← Errors and logging](errors-and-logging.md) · [Topics](../index.md) · [Async code inside a reaction →](async.md)
