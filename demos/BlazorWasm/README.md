# Fluorine on Blazor WebAssembly (prototype, step 1)

`AddFluorine()` registers one scheduler as `Scheduler`. `Person` gets it by injection and computes `Greeting` and `Probe`
on it. `<Observe>` (in `src/Fluorine.Blazor`) renders its content again when a register that content read changes. Its content is built once per render, as the recorded run of its reaction (`Reaction.Execute()`); a change only asks Blazor for a new render, which is posted to the browser loop because Blazor renders synchronously inside `StateHasChanged`.

Run: `dotnet run --project demos/BlazorWasm --urls http://127.0.0.1:5189`, open the page, and type in the box.

What was checked in headless Chrome (single-threaded WebAssembly, net8.0):

- `ThreadPool.UnsafeQueueUserWorkItem` runs the item later on the browser thread (managed thread 1).
- Inside a reaction `Scheduler.Current` is the pooled scheduler and `Reaction.Current` is set. In component code
  (event handlers, `OnInitialized`) `Scheduler.Current` is null, so components pass the injected scheduler to `new Reactor(...)`.
- `scheduler.Shutdown()` returns at once and the reactions stop. `Reactive.Shutdown()` called from a component throws
  `PlatformNotSupportedException` ("Cannot wait on monitors on this runtime"), because it waits for the scheduler to finish.

## Sorted set (second `<Observe>` section)

`TagsEditor` shows a `ReactiveSortedSet<string>` (`Tags.Set`, pre-filled with "blazor", "fluorine", "wasm") in its own
`<Observe>` block: the count and the tags in sorted order, each with a remove button. The input, "Add" and
"Add \"reactive\" in 300 ms" sit outside the block. Reading `Values` or `Count` while the block is built connects it to
the set, so an add or remove renders only that section again; typing in the name box does not. Each section shows its
own render counter (`renders`, `set renders`) and logs `render #n` / `set build #n` to the console.

Checked in headless Chrome (net8.0): the list starts as blazor, fluorine, wasm; adding "Bob" gives blazor, Bob,
fluorine, wasm; remove and the delayed add update the list and count. Adding "Bob" rendered the set section 3 times
(filling the input, clicking Add, the change) and the greeting section 0 times; typing in the name box rendered the
greeting section 3 times and the set section 0 times. No console exceptions besides the favicon 404.
