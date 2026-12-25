<p align="center"><img src="branding/fluorine-logo.png" alt="Fluorine logo" width="320"></p>

# Fluorine

A reactive programming library, provided in the same form on a variety of platforms.

Program state lives in registers. Code that must stay in step with that state is written as a reaction. A reaction does not declare its dependencies: whatever registers it reads while it runs become its dependencies, and when one changes, the reaction runs again.

This repository holds the C# implementation (the base library, with schedulers and bindings for WPF and WinForms) and the zero-dependency JavaScript ES module implementation in `js/`.

The core `Fluorine` project targets net48, net8.0, net9.0, net10.0 and net11.0. WPF types live in `Fluorine.Wpf` and WinForms types in `Fluorine.WinForms`, each targeting net48, net8.0-windows, net9.0-windows, net10.0-windows and net11.0-windows. The namespace is `Fluorine`; WPF XAML uses `assembly=Fluorine.Wpf`.

## Documentation: using Fluorine from JavaScript

The `js/` folder holds a zero-dependency ES module port for Node, browsers, and WebView2.

1. [Overview and first reaction](docs/js/index.md): Importing `js/src/index.js`, a first reaction in Node and the browser, and the single-threaded event-loop model.
2. [Registers, signals and ReactiveObject](docs/js/registers.md): `Register`, `Object.is` and custom `equals`, `Signal`, `unwrap`, and `ReactiveObject`.
3. [Reactors, reactions and pausing](docs/js/reactors-and-reactions.md): `Reactor`, `add`, `computed`, explicit disposal, `Reaction.current` / `isRecording`, `execute`, and `Reaction.pause`.
4. [Schedulers, timed runs and shutdown](docs/js/schedulers-and-timing.md): `Scheduler`, microtask and `setTimeout(0)` batching, `Scheduler.default`, `queue`, `run`, `Reaction.runAfter`, `Reaction.runNotBefore`, and `shutdown`.
5. [Errors and testing with FakeClock](docs/js/errors-and-testing.md): `ReactiveException`, `Reactive.unhandledException`, async reactions, and deterministic tests with `FakeClock`.
6. [Reactive collections](docs/js/collections.md): All ten reactive collections (`ReactiveArray`, `ReactiveList`, `ReactiveQueue`, sets, dictionaries, and `ReactiveMultiDictionary`), immutable pictures, `diff`, and `apply`.
7. [Browser demo: Three.js balls and arrows](docs/js/demo.md): Running `js/demo/server.mjs` and how the Three.js scene uses `ReactiveObject`, `ReactiveList`, and `Reaction.runAfter`.

## Documentation: using Fluorine from C#

The C# documentation is in four sections. Read the Guide in order; each topic builds on the ones before it. Collections, WPF and WinForms follow the Guide. The comparison to other frameworks follows, for both C# and JavaScript.

## Guide

1. [What Fluorine is](docs/topics/introduction.md): Registers hold state, reactions follow it. The one idea behind the library, and when to use it.
2. [Your first reaction](docs/topics/first-reaction.md): A complete program: a scheduler, two registers, a reactor and a reaction that keeps a full name up to date.
3. [Registers](docs/topics/registers.md): `Register<T>`, its `Value` property, `SetValue`, initial values and names.
4. [Reactions and dependencies](docs/topics/reactions.md): How a reaction discovers what it reads, and how its dependencies change from run to run.
5. [When reactions run](docs/topics/when-reactions-run.md): Queued runs, coalescing, the run guarantee and manual triggers.
6. [Equality: what counts as a change](docs/topics/equality.md): `object.Equals`, writes that change nothing, and how to choose sound value types.
7. [Reactors and lifetimes](docs/topics/reactors.md): Reactors own reactions; disposing a reactor or a reaction ends it cleanly.
8. [Schedulers](docs/topics/schedulers.md): `ThreadScheduler`, `PooledScheduler`, `DispatcherScheduler` and `WinFormsScheduler`, `Scheduler.Current`, `Scheduler.Default`, and queueing your own work.
9. [Threads and consistency](docs/topics/threads-and-consistency.md): Writing from any thread, what reactions on other threads see, and aggregate values for consistent state.
10. [Pausing: reads that do not subscribe](docs/topics/pausing.md): `Reaction.Pause` in its three shapes, and `Reaction.Current` / `Reaction.IsRecording`.
11. [Signal registers and shadow registers](docs/topics/signal-registers.md): A `Register` without a value, `TriggerReactions()`, and wrapping controls that hold their own data.
12. [Derived values, self-writes and cycles](docs/topics/derived-values.md): Reactions that write registers, reactions that follow a state, and reactions that create reactions.
13. [Computed values](docs/topics/computed.md): `Reactor.Computed` writes the result of a function into a register, which triggers only when the result changes.
14. [Errors and logging](docs/topics/errors-and-logging.md): Exceptions in reactions, `Reactive.UnhandledException`, `ReactiveException` and programming errors.
15. [Shutting down](docs/topics/shutdown.md): `Scheduler.Shutdown()` and `Reactive.Shutdown()`: stop, dispose, finish; `Scheduler.Run`.
16. [Async code inside a reaction](docs/topics/async.md): What part of an `async` lambda belongs to the run, and how to write one safely.
17. [Rules of thumb](docs/topics/rules-of-thumb.md): One reaction per thread, one entry and one exit, and a short checklist.
18. [The Reactive attribute and the source generator](docs/topics/reactive-attribute.md): `AddReactiveMethods` turns marked methods into reactions; the generator writes registers for partial properties.
19. [Timed runs](docs/topics/timed-runs.md): `Reaction.Trigger(TimeSpan)`, `Reaction.Suspend(TimeSpan)`, `Reaction.RunAfter`, `Reaction.RunNotBefore` and delayed `Queue`: running later, holding a reaction back, and actions that wait for a delay. The TimingDemo, available for WPF and WinForms, shows the permissive and the prohibitive approach side by side, and a conditional timer.
20. [Synchronous calls](docs/topics/synchronous-calls.md): `Scheduler.Run(Action)`, `Scheduler.Run<T>(Func<T>)` and `Reaction.Execute()` run work now and wait for it, for when you really insist on doing things synchronously.

## Collections

1. [Reactive sets](docs/topics/reactive-sets.md): `ReactiveSet<T>` for add, remove and membership; `Create` makes a hashed or sorted set; `Values` is the `SetVersion<T>` you enumerate and `Diff`.
2. [Reactive dictionaries](docs/topics/reactive-dictionaries.md): `ReactiveDictionary<TKey, TValue>` for add, replace and remove; `Create` makes a hashed or sorted dictionary; `Entries` is the `DictionaryVersion<TKey, TValue>` you enumerate and `Diff`.
3. [Reactive sorted sets](docs/topics/reactive-sorted-sets.md): `ReactiveSortedSet<T>` is the ordered kind of `ReactiveSet<T>`; `Create(preferSorting: true)` or `Create(IComparer<T>)` makes one; `Values` enumerates and `Diff` reports changes in comparer order.
4. [Reactive sorted dictionaries](docs/topics/reactive-sorted-dictionaries.md): `ReactiveSortedDictionary<TKey, TValue>` is the ordered kind of `ReactiveDictionary<TKey, TValue>`; `Create(preferSorting: true)` or `Create(IComparer<TKey>)` makes one; `Entries` enumerates and `Diff` reports changes in comparer order.
5. [Reactive multi-dictionaries](docs/topics/reactive-multi-dictionaries.md): `ReactiveMultiDictionary<TKey, TValue>` for a set of values per key, created with `Create`; `Entries` is the `MultiDictVersion<TKey, TValue>` you `Diff`.
6. [Reactive arrays](docs/topics/reactive-arrays.md): `ReactiveArray<T>` for a fixed row of slots; the indexer watches one slot, and `Version` diffs by index.
7. [Reactive lists](docs/topics/reactive-lists.md): `ReactiveList<T>` for insert, delete and presence; a position watch follows the index, and `Contains` follows whether a value occurs.
8. [Reactive queues](docs/topics/reactive-queues.md): `ReactiveQueue<T>` as a double-ended queue, first in, first out by default; `PushBack` and `PushFront` add at the tail and the head, `PopFront` and `PopBack` take from the head and the tail, and `Count` and `Clear` are reactive.

## WPF

1. [The WPF scheduler](docs/topics/wpf-scheduler.md): `DispatcherScheduler` attaches to the UI thread or starts a dispatcher thread, and what shutdown does to it.
2. [AutoNotify: notifying WPF](docs/topics/autonotify.md): Derive a model from `AutoNotify`, mark properties, and raise `PropertyChanged` when their getters change.
3. [Showing a reactive set in WPF](docs/topics/observable-collections.md): `ObservableCollectionConverter` keeps a WPF `ObservableCollection` in step with a reactive set or dictionary.

## WinForms

1. [The WinForms scheduler](docs/topics/winforms-scheduler.md): `WinFormsScheduler` attaches to the message loop in `OnLoad` or starts a message-loop thread, and what shutdown does to it.
2. [Binding a model to WinForms](docs/topics/winforms-binding.md): `FormsReactor` binds text, visibility and enabled state, with `TextConverter` for typed values.
3. [PersonEditor: one model in two windows](docs/topics/person-editor.md): A demo that shows the same `Person` in WinForms and WPF, and how to build and run it.

## Comparison to other frameworks

1. [Comparison with other frameworks](docs/topics/comparison.md): How Meteor Tracker, Compose, MobX, Knockout, Vue, the signals libraries and the .NET options map onto registers, recorded dependencies and scheduled runs.

Then compare topic by topic, with Fluorine shown in JavaScript and in C#:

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
