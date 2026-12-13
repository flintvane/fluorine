# Fluorine on Blazor WebAssembly (prototype, step 1)

`AddFluorine()` registers one `PuddleScheduler`. `Person` gets it by injection and computes `Greeting` and `Probe`
on it. `<Observe>` (in `src/Fluorine.Blazor`) renders its content again when a register that content read changes. Its content is built once per render, as the recorded run of its reaction (`PuddleScheduler.Execute`); a change only asks Blazor for a new render, which is posted to the browser loop because Blazor renders synchronously inside `StateHasChanged`.

Run: `dotnet run --project demos/BlazorWasm --urls http://127.0.0.1:5189`, open the page, and type in the box.

What was checked in headless Chrome (single-threaded WebAssembly, net8.0):

- `ThreadPool.UnsafeQueueUserWorkItem` runs the item later on the browser thread (managed thread 1).
- Inside a reaction `Scheduler.Current` is the pooled scheduler and `Reaction.Current` is set. In component code
  (event handlers, `OnInitialized`) `Scheduler.Current` is null, so components pass the injected scheduler to `new Reactor(...)`.
- `scheduler.Shutdown()` returns at once and the reactions stop. `Reactive.Shutdown()` called from a component throws
  `PlatformNotSupportedException` ("Cannot wait on monitors on this runtime"), because it waits for the scheduler to finish.
