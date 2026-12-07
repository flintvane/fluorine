# Fluorine on Blazor

`Fluorine.Blazor` lets a Blazor component show registers and render again when one of them changes. The page does not subscribe and does not call `StateHasChanged`. The shape matches WPF and WinForms: one scheduler for the UI loop, and a small adapter that reads the model while a reaction is recording.

The library targets `net8.0` and `net10.0`. The demos are `net8.0`. Version numbers are unchanged.

## Design

Two types, plus one registration method.

`BlazorScheduler` is a `Scheduler` for one renderer synchronisation context. `AddFluorine()` registers it as a scoped service. On Interactive Server a scope is one circuit. On Interactive WebAssembly the application scope is the scope components use. The scheduler attaches on the first call to `EnsureAttached` or `Enter`, which must run while `SynchronizationContext.Current` is the renderer context (a component's `OnInitialized` is such a moment). Resolving it at process startup, before that context exists, does not attach.

`Observe` is a component you wrap around existing markup. It owns one reactor and one reaction. While its child fragment renders, that reaction records. A later write queues a refresh. Disposing the component disposes the reactor. The scheduler lives on with the circuit.

```razor
@inject BlazorScheduler Scheduler

<Observe>
    <input @bind="Person.Name.Value" @bind:event="oninput" />
    <p>@Person.Greeting.Value</p>
</Observe>

@code {
    protected override void OnInitialized()
    {
        Scheduler.EnsureAttached();
        Person.Use(Scheduler);
    }
}
```

`@bind` is ordinary Razor. The get runs while the fragment renders, so it is recorded. The set runs from the DOM event, outside the reaction, and is a normal write. `Greeting` is a `Reactor.Computed` register, so the page reads a register and does not format the string itself. Both demos use `demos/BlazorShared/Person.cs` and `PersonEditor.razor`.

Interactive Server (`demos/BlazorServer`, `http://127.0.0.1:5188`) sets `@rendermode @(new InteractiveServerRenderMode(prerender: false))`. A `CircuitHandler` calls `Enter()` around each inbound activity, so `new Reactor()` inside an event handler sees this scheduler the way a WPF window sees `DispatcherScheduler` after `AttachToCurrent`. Interactive WebAssembly (`demos/BlazorWasm`, `http://127.0.0.1:5189`) does not need that handler: `EnsureAttached` installs the scheduler on the browser thread, and `Scheduler.Current` keeps returning it.

### Why the core library grew three hooks

A render has to record reads, and a circuit is not one thread. Those two facts do not fit the protected surface the other schedulers use. The hooks are internal or protected. No new public rule ids were added.

1. `Scheduler(bool bindToCallingThread)`. `false` does not install and does not announce. `Announce()` puts the scheduler on `Reactive`'s list without a thread, so `Reactive.Shutdown` still reaches it and `ForThread` does not. `ThreadScheduler.CreateNew` and `DispatcherScheduler.CreateNew` still pass `false` and then bind with `BindWithoutPublishing`, which is what that flag used to mean for them. The parameterless constructor still installs. The existing scheduler tests pass on net48, net8.0-windows and net10.0-windows.

2. `PushAmbient` and `IsOnLoop`. `Scheduler.Current` is the ambient scheduler when one was pushed, otherwise the thread-static scheduler. The ambient value is an `AsyncLocal`, so it flows across an `await` and does not stick to a thread-pool thread. `IsOnLoop` defaults to `IsOwnerThread`. `BlazorScheduler` also returns true when the ambient scheduler is itself or when `SynchronizationContext.Current` is the context it captured. `Shutdown` drains inline in that case. Waiting for a posted callback would deadlock, because the context runs one turn at a time and the callback cannot start until `Shutdown` returns.

3. `Reaction.HoldSubscriptions` and `Reaction.Record`. The reaction's own run only asks Blazor to render. It reads nothing, so the ordinary end-of-run unsubscribe would drop every dependency. `HoldSubscriptions` keeps them. The render calls `Record`, which runs the fragment as that reaction and then drops what this pass did not read. A host render (the first render, a parent rendering again) has no reaction running, so `Record` is its own pass. `Record` does not catch: a render exception reaches Blazor's error boundary.

`Observe` queues `StateHasChanged` for the turn after the reaction, instead of calling it inside the run. Blazor renders child components after the fragment returns. If the reaction were still current then, those children would subscribe it. Recording stops when the fragment returns, which is the same limit as the documentation on `Observe`.

Work is posted with `SynchronizationContext.Post`, one queued action per post. `Dispatcher.InvokeAsync` was not used: on an idle dispatcher it runs the callback inline, including on the thread that wrote the register, which breaks the rule that a trigger never runs a reaction inline. `Post` on the renderer context always yields.

On WebAssembly, `EnsureAttached` also calls `InstallOnCurrentThread`. The renderer thread is stable there. On the server it only announces. Installing on a thread-pool thread would pin `Scheduler.Current` to that pool thread for its life, and the next circuit turn may be a different thread.

## Alternatives rejected

**A `ThreadScheduler` plus a snapshot pushed to the renderer.** The reaction would run off the renderer thread. `StateHasChanged` would be a queued action whose reads are not recorded. The developer would be back to naming dependencies. That is the opposite of what WPF does, where the reaction runs on the dispatcher and reads the model itself.

**`Dispatcher.InvokeAsync` as the schedule primitive.** It can run inline when the context is idle. A write from a handler would then run the reaction before the write returned, and a write from a background thread would run it on that thread.

**Installing the server scheduler on whatever pool thread first touched it.** The circuit does not own that thread. `Scheduler.Current` would leak onto it, `ForThread` would lie, and `Uninstall` only clears the thread that runs it.

**`AutoNotify` / `INotifyPropertyChanged` alone.** The component would still subscribe or call `StateHasChanged`. WPF gets away with `INotifyPropertyChanged` because the binding engine listens. Blazor has no such listener for an arbitrary register.

**A `FormsReactor`-style list of `Bind*` calls.** Explicit, and it does not match Razor. A wrapper around the markup the page already has is less scaffolding.

**A base class instead of a wrapper.** A page that already has a base class cannot take a second one. `Observe` can be dropped around existing markup. It is sealed so it is not a second framework. A component that wants the same behaviour can do what `Observe` does: one reactor, `HoldSubscriptions` in the reaction, `Record` around the markup that reads.

**One reaction per binding.** More bookkeeping, and a computed value is already its own reaction. One reaction per wrapper matches one reaction per WinForms binding group.

**Referencing `Microsoft.AspNetCore.Components.Server` from the library.** That assembly is not on a WebAssembly host. The circuit hook stays in the server demo. The library references the `Microsoft.AspNetCore.Components.Web` package rather than a shared framework, for the same reason: a WebAssembly host has no `Microsoft.AspNetCore.App`.

**bUnit.** The existing tests use xunit 2.4.2. A small `Renderer` subclass drives the same render pipeline without another package. The warnings for using `RenderTree` types are suppressed in the test project.

## Where a spec rule does not fit

The C# spec is stricter than `semantics.md` 11.3, which already says a platform without a single loop supplies its own scheduler and may choose how a thread finds it. The mismatches below are with `semantics-cs.md` and with the rules in `llms.md` that restate it. No rule text was rewritten and no Blazor rule id was invented.

**The loop is not one thread** (`semantics.md` 1.1, 11.1; `semantics-cs.md` 3.6, 3.13; `R-SCHED-1`, `R-SCHED-2`). Interactive Server serialises turns, and each turn may run on a different thread-pool thread. `BlazorScheduler` does not install itself. `Scheduler.Current` is the ambient scheduler during `Enter` and during work the scheduler runs, and null afterwards. `ForThread` does not return it. WebAssembly does install, because that thread is stable, so on the browser the C# rules hold.

**A thread is not owned for life** (`semantics-cs.md` 3.13, 3.14). The server scheduler has no owner thread. Two circuits mean two schedulers and neither occupies a thread. A pool thread can run a turn of one circuit and later a turn of another. `PushAmbient` is what makes that safe. Permanently installing would make the second circuit throw "this thread already has a scheduler".

**Shutdown cannot wait for a posted turn** (`semantics.md` 11.16; `semantics-cs.md` 3.8; `R-SCHED-8`). Called on the renderer context, `Shutdown` has to drain the in-memory queue before it returns. `IsOnLoop` is that test. `Reactive.Shutdown` (`R-SCHED-9`) still shuts down every scheduler in the process, which on a server is every circuit. The scoped `Dispose` shuts down that circuit's scheduler only. Disposing the scheduler from inside a reaction still throws, so `Observe.Dispose` disposes the reactor and leaves the scheduler to the scope.

**The reaction run is not the render** (`semantics.md` 11.9a; `R-TRIG-1`, `R-TRIG-4`, `R-READ-4`). A trigger posts. The reaction runs on a later turn, holds its subscriptions, and posts `StateHasChanged`. The render is the turn after that. Reads are recorded there, not in the reaction lambda. When a batch is already open, Blazor defers the render further; the hold lasts until `Record` runs. A write in that window still triggers, because the subscriptions were not dropped. The cost is a second queued turn for the render, not a missed update.

**The first run is queued and reads nothing** (`R-RXN-1`). `Add` queues a run. The host's first render has usually recorded already, and the queued run only requests a second render. The demos accept that extra first render. `Greeting` is initialised to `Format("Ada")` so the computed reaction's first write is equal and does not request a third (`R-COMP-2`).

**Host renders and event handlers do not record** (`R-READ-2`, `R-READ-9`). A parent rendering again, or the first render, would see no reaction. `Record` opens one for the fragment only. A DOM handler is not a reaction: `@bind`'s setter is a write, which is what we want. Nothing pauses around the render. WinForms pauses because `TextChanged` fires inside the reaction while it assigns the control. Blazor does not assign the input from inside the reaction.

**A render exception is not only a logged reaction exception** (`semantics.md` 8.2, 8.3; `R-EXC-3`). The renderer called the fragment. `Record` lets the exception propagate so an error boundary can show it. The reaction lambda itself still logs through `Reactive.UnhandledException`. An exception from a queued `StateHasChanged` is a queued action and is logged only if it escapes the renderer. The renderer catches a render exception first.

**Nested recording** (`semantics.md` 10.4, 11.8; `R-SCHED-6`). An inner `Observe` is rendered after the outer fragment's `Record` returns, so each wrapper records its own fragment. If a render of `Observe` does run while some other reaction is already current, it does not call `Record`. Starting a second reaction would throw, and those reads belong to the reaction that is already running.

**Prerender.** A prerender is a different DI scope and may not be the interactive renderer's context. `EnsureAttached` would capture the wrong context, or none. The server demo turns prerender off. The library does not try to render registers during prerender.

**`CreateCopy`.** `SynchronizationContext.CreateCopy` returns a different instance that shares the queue. `IsOnLoop` uses reference equality with the instance captured at `EnsureAttached`. A turn whose `Current` is a copy would not count as the loop, and `Shutdown` on that turn would wait for a callback that cannot run. The circuit handler's `Enter` also makes `IsOnLoop` true, which covers turns that go through the handler. This was not observed with the stock renderer; it is not proven for a copied context.

## Open questions for the specification

1. Should a scheduler be allowed to have no owner thread, with `Current` defined as "the scheduler of this turn" rather than "the scheduler of this thread"? `semantics.md` 11.3 leaves the lookup to the platform. `semantics-cs.md` 3.6 does not. Blazor Server needs the weaker rule, and WebAssembly satisfies the stronger one.

2. Is an ambient scheduler, flowing across `await` and restored on dispose, an acceptable way for a platform to implement "the scheduler of this turn"? It is process-wide only in the sense that `Reactive` holds the list. It does not occupy a thread.

3. May a platform split "the run" from "the read"? Blazor's render is scheduled by the renderer, not by Fluorine. `HoldSubscriptions` plus a later `Record` keeps `R-READ-4` (drop what this pass did not read) without pretending that `StateHasChanged` is the reaction. If the spec requires the reads to happen inside the queued run, this design is non-conforming and the renderer would have to be called synchronously from `Run`. That reintroduces child-component reads and depends on Blazor rendering synchronously, which it does only when no batch is open.

4. Should `Reactive.Shutdown` stay process-wide when a scheduler's lifetime is a circuit? A server process has many circuits. Shutting all of them down from one request is the current rule (`semantics.md` 11.17) and it is the wrong scope. The implementation keeps the rule and documents `Dispose` as the per-circuit shutdown.

5. Where should a render exception go? The spec logs exceptions that reach the loop and have no caller. A Blazor render has a caller, the renderer. Propagating matches `R-EXC-3` if the renderer is the caller, and conflicts with it if every failed update must also be logged. This design does not log a render exception that the renderer catches.

6. Is the double first render acceptable, or should a host be able to supply the first recording pass so `Add` does not queue an empty run? Changing that would touch `R-RXN-1` for every platform.

7. Interactive Server prerender: is there a supported moment at which the interactive synchronisation context is current before the first interactive render? Until there is, attaching during prerender is a programming error.

8. `SynchronizationContext` identity. Does the stock renderer guarantee that `SynchronizationContext.Current` during a turn is the same instance the dispatcher uses for `CheckAccess`? The in-process tests pass against `Dispatcher.CreateDefault()`, which uses that context. A copied context (`CreateCopy`) is an open risk for `IsOnLoop` and has not been tested.

## What was verified

`tests/Fluorine.Blazor.Tests` passed on net8.0 and net10.0: the scheduler does not run work inline, a shutdown on the context drains without waiting for another turn, one turn runs one action, a server attach does not pin the thread, a name write updates the computed greeting, and a register the fragment does not read does not render again until a later render reads it.

`Cs3_SchedulerTests` passed on net48, net8.0-windows and net10.0-windows after the scheduler constructor change (46 tests on each).

Both demos build. Each host answered HTTP 200 on its launch URL (`blazor.web.js` on the server, `blazor.webassembly.js` on the wasm host). Prerender is off, so the server response is the document shell and does not contain the greeting. No browser was available, so the circuit socket, the wasm runtime, and typing into the input were not exercised. `OperatingSystem.IsBrowser()` is false in the test process, so the install-on-thread branch was not executed. `InstallOnCurrentThread` itself is the same path the other schedulers use.
