[← Errors and logging](errors-and-logging.md) · [Topics](../index.md) · [Async code inside a reaction →](async.md)

# 23. Shutting down

A shutdown lets a scheduler finish its queued work, disposes the reactors that are still alive, and returns when that is done.

## One scheduler

```csharp
io.Shutdown();
```

`Scheduler.Shutdown()` (cs 3.8, §11.15, §11.16):

1. runs every reaction and action that was already queued;
2. ignores work that arrives after the shutdown began, including work queued by the reactions being drained;
3. disposes the reactors of the scheduler that are still alive, which disconnects their reactions from their registers;
4. returns.

It can be called from any thread. On the scheduler's own thread, outside a reaction, the call processes what is still open itself. A second call waits for the same shutdown to finish.

A `ThreadScheduler` thread ends after its shutdown (cs 4.3). A `WinFormsScheduler` created with `CreateNew` ends its message loop after shutdown; one attached with `AttachToCurrent` leaves the application's loop running (cs 3.7).

## Every scheduler at once

```csharp
Reactive.Shutdown();
```

`Reactive.Shutdown()` tells every scheduler to finish, all at once, and returns when all of them are done (cs 3.11, §11.17). This is the call for the end of an application:

```csharp
protected override void OnExit(ExitEventArgs e)   // WPF App
{
    Reactive.Shutdown();
    base.OnExit(e);
}
```

A `DispatcherScheduler` attached with `AttachToCurrent()` leaves the dispatcher running after its shutdown; the application ends it as usual. One created with `DispatcherScheduler.CreateNew` ends its dispatcher thread once the work is drained.

## After a shutdown

- `Scheduler.Current` is `null` on that thread (cs 3.6).
- Work offered to the scheduler is dropped silently (cs 3.2, 3.3).
- A reactor created on it behaves as disposed: `Add` returns `null` (cs 2.4).

## Shutdown from inside a reaction

A reaction cannot wait for its own loop to finish. Calling `Scheduler.Shutdown()` or `Reactive.Shutdown()` from a reaction throws `ReactiveException` (cs 3.8, 3.11). Queue the shutdown as ordinary work, or call it from outside the loop.

---

*Spec references: §11.15-11.17; cs 2.4, 3.6, 3.7, 3.8, 3.11, 4.3. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Errors and logging](errors-and-logging.md) · [Topics](../index.md) · [Async code inside a reaction →](async.md)
