[← Showing a reactive set in WPF](observable-collections.md) · [Topics](../index.md) · [Binding a model to WinForms →](winforms-binding.md)

# 1. The WinForms scheduler

`WinFormsScheduler` runs reactions on the WinForms message loop. It is in `Fluorine.WinForms`, and the namespace is `Fluorine`. It derives from the abstract class `Scheduler`, like every scheduler ([Schedulers](schedulers.md)). Reference `Fluorine` and `Fluorine.WinForms` from a WinForms application.

## Attaching to the UI thread

```csharp
// After the message loop has started, for example in OnLoad:
WinFormsScheduler.AttachToCurrent();
```

The calling thread must have the WinForms `SynchronizationContext`; otherwise the call throws `ReactiveException` (cs 6.1). That context is installed when the message loop starts, not when a form or control is constructed. `Application.Run(new Form())` constructs the form first, so attach in `OnLoad` (or after `Application.Run` has begun), as [PersonEditor](person-editor.md) does.

## Starting a message-loop thread

`WinFormsScheduler.CreateNew(name)` behaves as `ThreadScheduler.CreateNew` (cs 4.2, 6.1), with a WinForms message loop in place of the event loop, on a single-threaded apartment thread. Create the form there with `scheduler.Run(() => ...)`.

## Timed runs

`WinFormsScheduler` honours timed scheduling: a delayed trigger, a suspension and a delayed action take effect at the times given ([Timed runs](timed-runs.md)). A delayed item waits on a `System.Windows.Forms.Timer` on the UI thread, so nothing on the message loop is held while it waits.

`demos/TimingDemo.WinForms` shows timed runs on a `WinFormsScheduler`: the permissive and prohibitive approaches side by side, and a conditional timer ([Timed runs](timed-runs.md)).

## Shutdown

When shutdown has finished, a scheduler ends a loop it created and leaves a loop it attached to running (cs 3.7, [Shutting down](shutdown.md)).

## Binding controls

To bind text, visibility and enabled state, use `FormsReactor` ([Binding a model to WinForms](winforms-binding.md)).

---

*Spec references: cs 3.7, 4.2, 6.1. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Showing a reactive set in WPF](observable-collections.md) · [Topics](../index.md) · [Binding a model to WinForms →](winforms-binding.md)
