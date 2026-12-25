[← Computed values](computed.md) · [Topics](../index.md) · [Shutting down →](shutdown.md)

# 14. Errors and logging

A reaction never stops its event loop. Errors are reported through one event.

## Exceptions in a reaction

```csharp
reactor.Add(() => preview.Image = Image.FromFile(path.Value));
```

If `Image.FromFile` throws, the run ends, the exception is logged, and the loop continues. The reaction keeps the dependencies it read up to the exception, so the next change of `path` runs it again. A reaction that throws before reading anything runs again only on a manual `Trigger()`.

## Reactive.UnhandledException

Every logged error is raised through one static event:

```csharp
Reactive.UnhandledException += ex =>
    Trace.TraceError(ex.ToString());
```

- The event is of type `Action<Exception>`.
- With no handler attached, a warning is written to the console.
- When a handler throws, both errors are written to the console, and the loop continues.

An exception thrown by a reaction or by a queued action is passed as it is, unwrapped. `ReactiveException` is the type of the errors Fluorine itself detects.

## Programming errors

ReactiveException signals an issue with the usage of the Fluorine library. It is thrown to the caller as an ordinary exception and is not logged. These are all the cases:

| Case | Thrown by |
|---|---|
| Creating a reactor on a thread without a scheduler, when `Scheduler.Default` is also null | `new Reactor()` |
| Passing a null scheduler to a reactor, when `Scheduler.Default` is also null | `new Reactor(null)` |
| Attempting to create a second scheduler on a thread | `CreateNew`, or `AttachToCurrent` of another type |
| Starting a reaction while another one runs on the same thread (see [Rules of thumb](rules-of-thumb.md)) | the nested reaction start |
| Executing a reaction inline off the logical thread of its scheduler, or while a reaction records | `Reaction.Execute()` |
| Running work on a scheduler that finishes before the work ran | `Scheduler.Run(Action)`, `Scheduler.Run<T>(Func<T>)` |
| Attaching WinForms on a thread without a WinForms context | `WinFormsScheduler.AttachToCurrent()` |
| Diffing a collection picture against a picture of another collection | `Version.Diff(previous)` of a set, dictionary or multi-dictionary |
| Apply step that does not fit the target | `Apply` of a set, dictionary or multi-dictionary |
| An `Apply` change of kind `Updated` | `Apply` of a multi-dictionary |

Every other exception, from the .NET libraries or from your own code, including an overridden `Queue(Action)`, keeps its own type. It reaches its caller, or `Reactive.UnhandledException`, as it is.

Logging through `Reactive.UnhandledException` is for exceptions from user code that has no caller to receive them: an unhandled exception from a reaction or from a queued action. An exception from the action of `Run`, or of `CreateNew(name, action)`, has a caller: it is thrown again there and is not logged.

## Writes and triggers

Triggering and queueing raise no exceptions of their own. An exception from the platform underneath, such as the WPF dispatcher, propagates unchanged. The only exception a write can raise is one from the value's own `Equals` ([Equality](equality.md)).

*Elsewhere: the same scenario in MobX, Vue, Solid, Knockout, Tracker, SignalsDotnet and Rx.NET: [Side by side: Errors](side-by-side/errors.md).*

[← Computed values](computed.md) · [Topics](../index.md) · [Shutting down →](shutdown.md)
