<p align="center"><img src="branding/fluorine-logo.png" alt="Fluorine logo" width="320"></p>

# Fluorine

A reactive programming library, provided in the same form on a variety of platforms.

Program state lives in registers. Code that must stay in step with that state is written as a reaction. A reaction does not declare its dependencies: whatever registers it reads while it runs become its dependencies, and when one changes, the reaction runs again.

This repository holds the C# implementation: the base library, with schedulers and bindings for WPF, WinForms and Blazor.

The core `Fluorine` project targets net48, net8.0 and net10.0. WPF types live in `Fluorine.Wpf` and WinForms types in `Fluorine.WinForms`, each targeting net48, net8.0-windows and net10.0-windows. Blazor types live in `Fluorine.Blazor`, targeting net8.0 and net10.0. The namespace is `Fluorine`; WPF XAML uses `assembly=Fluorine.Wpf`.

## Documentation: using Fluorine from C#

The documentation is in four sections. Read the Guide in order; each topic builds on the ones before it. WPF and WinForms follow the Guide, then the comparison to other frameworks.

## Guide

1. [What Fluorine is](docs/topics/introduction.md): Registers hold state, reactions follow it. The one idea behind the library, and when to use it.
2. [Your first reaction](docs/topics/first-reaction.md): A complete program: a scheduler, two registers, a reactor and a reaction that keeps a full name up to date.
3. [Registers](docs/topics/registers.md): `Register<T>`, its `Value` property, `SetValue`, initial values and names.
4. [Reactions and dependencies](docs/topics/reactions.md): How a reaction discovers what it reads, and how its dependencies change from run to run.
5. [When reactions run](docs/topics/when-reactions-run.md): Queued runs, coalescing, the run guarantee and manual triggers.
6. [Equality: what counts as a change](docs/topics/equality.md): `object.Equals`, writes that change nothing, and how to choose sound value types.
7. [Reactors and lifetimes](docs/topics/reactors.md): Reactors own reactions; disposing a reactor or a reaction ends it cleanly.
8. [Schedulers](docs/topics/schedulers.md): `ThreadScheduler`, `DispatcherScheduler` and `WinFormsScheduler`, `Scheduler.Current`, and queueing your own work.
9. [Threads and consistency](docs/topics/threads-and-consistency.md): Writing from any thread, what reactions on other threads see, and aggregate values for consistent state.
10. [Pausing: reads that do not subscribe](docs/topics/pausing.md): `Reaction.Pause` in its three shapes, and `Reaction.Current` / `Reaction.IsRecording`.
11. [Signal registers and shadow registers](docs/topics/signal-registers.md): A `Register` without a value, `TriggerReactions()`, and wrapping controls that hold their own data.
12. [Reactive sets](docs/topics/reactive-sets.md): `ReactiveSet<T>` for add, remove and membership; `Create` makes a hashed or sorted set; `Values` is the `SetVersion<T>` you enumerate and `Diff`.
13. [Reactive dictionaries](docs/topics/reactive-dictionaries.md): `ReactiveDictionary<TKey, TValue>` for add, replace and remove; `Create` makes a hashed or sorted dictionary; `Entries` is the `DictionaryVersion<TKey, TValue>` you enumerate and `Diff`.
14. [Reactive sorted sets](docs/topics/reactive-sorted-sets.md): `ReactiveSortedSet<T>` is the ordered kind of `ReactiveSet<T>`; `Create(preferSorting: true)` or `Create(IComparer<T>)` makes one; `Values` enumerates and `Diff` reports changes in comparer order.
15. [Reactive sorted dictionaries](docs/topics/reactive-sorted-dictionaries.md): `ReactiveSortedDictionary<TKey, TValue>` is the ordered kind of `ReactiveDictionary<TKey, TValue>`; `Create(preferSorting: true)` or `Create(IComparer<TKey>)` makes one; `Entries` enumerates and `Diff` reports changes in comparer order.
16. [Reactive multi-dictionaries](docs/topics/reactive-multi-dictionaries.md): `ReactiveMultiDictionary<TKey, TValue>` for a set of values per key, created with `Create`; `Entries` is the `MultiDictVersion<TKey, TValue>` you `Diff`.
17. [Reactive arrays](docs/topics/reactive-arrays.md): `ReactiveArray<T>` for a fixed row of slots; the indexer watches one slot, and `Version` diffs by index.
18. [Reactive lists](docs/topics/reactive-lists.md): `ReactiveList<T>` for insert, delete and presence; a position watch follows the index, and `Contains` follows whether a value occurs.
19. [Reactive queues](docs/topics/reactive-queues.md): `ReactiveQueue<T>` for a first-in, first-out queue; `Pop` and `TryPop` follow the head, and `Push` adds at the tail.
20. [Derived values, self-writes and cycles](docs/topics/derived-values.md): Reactions that write registers, reactions that follow a state, and reactions that create reactions.
21. [Computed values](docs/topics/computed.md): `Reactor.Computed` writes the result of a function into a register, which triggers only when the result changes.
22. [Errors and logging](docs/topics/errors-and-logging.md): Exceptions in reactions, `Reactive.UnhandledException`, `ReactiveException` and programming errors.
23. [Shutting down](docs/topics/shutdown.md): `Scheduler.Shutdown()` and `Reactive.Shutdown()`: drain, dispose, return.
24. [Async code inside a reaction](docs/topics/async.md): What part of an `async` lambda belongs to the run, and how to write one safely.
25. [Rules of thumb](docs/topics/rules-of-thumb.md): One reaction per thread, one entry and one exit, and a short checklist.
26. [The Reactive attribute and the source generator](docs/topics/reactive-attribute.md): `AddReactiveMethods` turns marked methods into reactions; the generator writes registers for partial properties.

## WPF

1. [AutoNotify: notifying WPF](docs/topics/autonotify.md): Derive a model from `AutoNotify`, mark properties, and raise `PropertyChanged` when their getters change.
2. [Showing a reactive set in WPF](docs/topics/observable-collections.md): `ObservableCollectionConverter` keeps a WPF `ObservableCollection` in step with a reactive set or dictionary.

## WinForms

1. [Binding a model to WinForms](docs/topics/winforms-binding.md): `FormsReactor` binds text, visibility and enabled state, with `TextConverter` for typed values.
2. [PersonEditor: one model in two windows](docs/topics/person-editor.md): A demo that shows the same `Person` in WinForms and WPF, and how to build and run it.

## Blazor

`Fluorine.Blazor` is a scheduler for the renderer synchronisation context and an `<Observe>` wrapper. Markup inside the wrapper reads registers and renders again when one changes. The same `Person` model is hosted twice: `dotnet run --project demos/BlazorServer` (Interactive Server, prerender off) and `dotnet run --project demos/BlazorWasm` (Interactive WebAssembly). The design, the alternatives it rejected, and the scheduler rules that do not fit a circuit are in [BLAZOR-NOTES.md](BLAZOR-NOTES.md).

## Comparison to other frameworks

1. [Comparison with other frameworks](docs/topics/comparison.md): How Meteor Tracker, Compose, MobX, Knockout, Vue, the signals libraries and the .NET options map onto registers, recorded dependencies and scheduled runs.

Then compare topic by topic:

- [First reaction](docs/topics/side-by-side/first-reaction.md)
- [Dynamic dependencies](docs/topics/side-by-side/dynamic-dependencies.md)
- [Coalesced runs](docs/topics/side-by-side/coalesced-runs.md)
- [Untracked reads](docs/topics/side-by-side/untracked-reads.md)
- [Derived values and self-writes](docs/topics/side-by-side/derived-and-self-writes.md)
- [Errors](docs/topics/side-by-side/errors.md)
- [Dispose](docs/topics/side-by-side/dispose.md)
- [Async in a reaction](docs/topics/side-by-side/async.md)

## License

Copyright (c) 2026 Werner Van Belle. Released under the [MIT License](LICENSE).
