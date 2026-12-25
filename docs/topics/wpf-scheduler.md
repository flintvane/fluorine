[← Reactive queues](reactive-queues.md) · [Topics](../index.md) · [AutoNotify: notifying WPF →](autonotify.md)

# 1. The WPF scheduler

`DispatcherScheduler` runs reactions on a WPF `Dispatcher`. It is in `Fluorine.Wpf`, and the namespace is `Fluorine`. It derives from the abstract class `Scheduler`, like every scheduler ([Schedulers](schedulers.md)).

## Attaching to the UI thread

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

`AttachToCurrent` attaches a scheduler to the calling thread's dispatcher; calling it again returns the same scheduler. A thread has at most one scheduler, of any type ([Schedulers](schedulers.md)).

## Starting a dispatcher thread

`DispatcherScheduler.CreateNew(name, sta)` starts a new dispatcher thread, like `ThreadScheduler.CreateNew`. The thread is a single-threaded apartment thread only when `sta` asks for it. Windows need one, so a thread that hosts windows is created with `DispatcherScheduler.CreateNew("ui", ApartmentState.STA)`.

## Timed runs

`DispatcherScheduler` honours timed scheduling: a delayed trigger, a suspension and a delayed action take effect at the times given ([Timed runs](timed-runs.md)). A delayed item waits on a `DispatcherTimer`, so nothing on the dispatcher is held while it waits.

## Shutdown

A `DispatcherScheduler` attached with `AttachToCurrent()` leaves the dispatcher running after its shutdown; the application ends it as usual. One created with `DispatcherScheduler.CreateNew` ends its dispatcher thread ([Shutting down](shutdown.md)).

## Notifying WPF bindings

To notify WPF bindings, derive the model from `AutoNotify` ([AutoNotify](autonotify.md)). Construct it on the dispatcher thread, after that thread has a `DispatcherScheduler`. [PersonEditor](person-editor.md) creates its WPF scheduler with `CreateNew`.

[← Reactive queues](reactive-queues.md) · [Topics](../index.md) · [AutoNotify: notifying WPF →](autonotify.md)
