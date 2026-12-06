# Fluorine: reference for LLM coding agents

Fluorine is a reactive programming library for C#. State lives in registers. Code that must stay in step with that state is a reaction. A reaction declares no dependencies: every register it reads while it runs becomes a dependency, and a change to one of them queues another run on the reaction's event loop. Dependencies are rediscovered on every run.

Fluorine is not Rx, `INotifyPropertyChanged` or MobX: there is no `Subscribe`, no change event on a register, no operator chain, and no synchronous propagation.

| Package (assembly) | Contents | Target frameworks |
|---|---|---|
| `Fluorine` | registers, reactors, reactions, `Scheduler`, `ThreadScheduler`, `Reactive`, reactive collections, `AutoNotify` | net48, net8.0, net10.0 |
| `Fluorine.Wpf` | `DispatcherScheduler`, `ObservableCollectionConverter`, `DictionaryViewMode` | net48, net8.0-windows, net10.0-windows |
| `Fluorine.WinForms` | `WinFormsScheduler`, `FormsReactor`, `TextConverter<T>`, `TextConverters` | net48, net8.0-windows, net10.0-windows |

Version 0.1.0. Every type is in the namespace `Fluorine`; XAML uses `xmlns:fluorine="clr-namespace:Fluorine;assembly=Fluorine.Wpf"`. `cs 12.16` refers to `spec/semantics-cs.md` and `§4.4` to `spec/semantics.md`, both in the repository (github.com/flintvane/fluorine) next to `docs/topics/`.

## 1. Mental model

1. A `Register<T>` holds a value. Reading `Value` inside a running reaction subscribes that reaction.
2. A write of a value that is not `object.Equals` to the stored one stores it, then triggers the subscribed reactions. An equal write does nothing.
3. Triggering queues a run on the reaction's scheduler and returns; a reaction never runs inline.
4. A `Reactor` creates and owns reactions (`reactor.Add(() => ...)`) and is bound to one `Scheduler`. Disposing the reactor disposes its reactions.
5. A `Scheduler` is one event loop on one thread, running queued reactions one at a time. Supplied: `ThreadScheduler`, `DispatcherScheduler`, `WinFormsScheduler`.
6. Registers can be read and written from any thread. Reactions run only on their scheduler's thread.
7. Runs coalesce: a reaction sees the latest state, not every intermediate value.
8. Collections publish immutable pictures (versions). `newer.Diff(older)` lists the net changes; `target.Apply(changes)` replays them.
9. `Reactive.Shutdown()` drains every scheduler and disposes every reactor. Call it at the end of the program.

## 2. Type chooser

| Job | Type | Create | A read records |
|---|---|---|---|
| One value | `Register<T>` | `new Register<T>()`, `new Register<T>(initial)` | `Value` getter: that register |
| Signal with no value | `Register` | `new Register()` | `RecordRead()`; fire with `TriggerReactions()` |
| Set | `ReactiveSet<T>` | `ReactiveSet<T>.Create(...)` | `Contains(x)`: presence of x. `Values`, `Count`, enumeration: whole set |
| Dictionary | `ReactiveDictionary<TKey,TValue>` | `ReactiveDictionary<TKey,TValue>.Create(...)` | `ContainsKey`: presence. `TryGetValue`, indexer: that key's value. `Entries`, `Keys`, `Values`, `Count`, enumeration: whole |
| Set of values per key | `ReactiveMultiDictionary<TKey,TValue>` | `ReactiveMultiDictionary<TKey,TValue>.Create(...)` | `ContainsKey`: presence. `TryGetValues`, `Contains(k,v)`: the whole group of k. `Entries`, `Keys`, `Count`, `KeyCount`, enumeration: whole |
| Fixed-length slots | `ReactiveArray<T>` | `new ReactiveArray<T>(length)` or `(IEnumerable<T>)` | indexer: that slot. `Value`, `Count`, `Length`, enumeration: whole |
| Sequence | `ReactiveList<T>` | `new ReactiveList<T>()` or `(IEnumerable<T>)` | indexer: that position. `Contains(x)`: whether x occurs. `Value`, `Count`, `IndexOf`, enumeration: whole |
| FIFO of work items | `ReactiveQueue<T>` | `new ReactiveQueue<T>()` or `(IEnumerable<T>)` | `Pop`, `TryPop`: whether a new head is available |
| Derived value | `reactor.Computed(register, func)` | register is yours | (the function's reads) |
| WPF `INotifyPropertyChanged` | `AutoNotify` | derive, mark getters `[AutoNotify]` | (the getters' reads) |
| Text, visibility, enabled in WinForms | `FormsReactor` | `new FormsReactor()` | (the read functions' reads) |

`Create` overloads (cs 12.23, 12.39):
- Set and dictionary: `Create()`, `Create(IEqualityComparer<T>)` (hashed), `Create(IComparer<T>)` (sorted), `Create(bool preferSorting)`; the dictionary's comparers are on `TKey`.
- Multi-dictionary: `Create(keyComparer, valueComparer)`, each an `IEqualityComparer<>` or an `IComparer<>` (four combinations), and `Create(bool preferSortedKeys = false, bool preferSortedValues = false)`.
- `preferSorting: true` gives a sorted collection when the type is comparable (`IComparable<T>`, `IComparable`, an enum, or a `Nullable` of those), and quietly a hashed one otherwise. `KeysSorted` and `ValuesSorted` report a multi-dictionary's result.
- Runtime types: `ReactiveHashedSet<T>`, `ReactiveSortedSet<T>`, `ReactiveHashedDictionary<TKey,TValue>`, `ReactiveSortedDictionary<TKey,TValue>`. Declare variables as `ReactiveSet<T>` and `ReactiveDictionary<TKey,TValue>`.
- `StringComparer` is both comparer kinds: cast it, `Create((IEqualityComparer<string>)StringComparer.OrdinalIgnoreCase)`.
- No `Create` takes initial contents: create, then `Set`.

## 3. Core rules

1. A read is recorded only while a reaction runs on the reading thread and recording is not paused (cs 1.3, 2.22, §1.9). Reads in event handlers, on other threads, after an `await`, or outside a reaction record nothing.
2. A read subscribes before the value is returned; a write stores before it triggers (§7.1, §7.2). After each run, registers not read in that run are unsubscribed (§7.3), so a branch not taken creates no dependency.
3. Equality is `object.Equals(value, stored)` (cs 1.16). An equal write stores and triggers nothing (§3.2). Reference types need an `Equals(object)` override or immutable value semantics; mutating a stored object in place triggers nothing. An exception from `Equals` reaches the writer; nothing is stored or triggered (cs 1.17).
4. `SetValue(v)` returns true when the value changed. `SetValue(v, out old)` also yields the previous value and records no read (cs 1.14, 1.15). The initial-value constructor triggers nothing (cs 1.7).
5. `Register.TriggerReactions()` triggers all readers regardless of equality (§4.5). `Reaction.Trigger()` queues one run (cs 2.15).
6. A reaction runs only on the scheduler of its reactor, one at a time, first come first served, never inline in `Add` or in a write (cs 2.8, 3.2, §11.7, §11.9).
7. A reaction is queued at most once. Triggers before its run starts coalesce; a trigger during a run queues one more (§4.4). After the last write to a register, each reaction that read it runs at least once; intermediate values can be skipped (§4.1, §4.2).
8. A reaction that writes a register it reads triggers itself; its next run goes to the end of the queue (§6.1, §14.7). There is no cycle detection (§6.2). A reaction that creates reactions on every run without reuse never ends (§14.3).
9. `new Reactor()` takes `Scheduler.Current`; with no scheduler it throws `ReactiveException`, as does `new Reactor(null)` (cs 2.2, 2.3).
10. A reaction never runs a nested message pump: no `ShowDialog`, `Application.DoEvents`, `Dispatcher.PushFrame` (cs 3.15, §10.3); a second reaction starting on the thread throws `ReactiveException` (cs 3.16). Show dialogs with `reactor.Queue(() => ...)`.
11. An exception thrown by a reaction ends that run, keeps the dependencies read before the throw, and is raised unwrapped through the static event `Reactive.UnhandledException` (`Action<Exception>`); with no handler a warning goes to the console, and the loop continues (cs 7.1, 7.3, §8.1). Exceptions from `Queue(Action)` actions and from the `initial` action of `CreateNew` are raised the same way. `ReactiveException` marks a usage error: thrown to the caller, not logged (cs 7.2).
12. A reaction can see registers from different moments; there is no atomic multi-register write (§5.1, §11.13). State that must be consistent is one immutable value in one register (§5.3).
13. `Reactor.Computed<T>(Register<T> register, Func<T> func, bool disposeOld = false)` adds a reaction that writes `func()` into your register; readers are triggered only when the result changes. The register keeps its value until the queued first run (cs 8).
14. `Reaction.Pause()` (an `IDisposable`), `Reaction.Pause(Action)` and `Reaction.Pause<T>(Func<T>)` make reads unrecorded and nest (cs 2.24). Writes in a pause still trigger (§6.3). `Reaction.Current` and `Reaction.IsRecording` describe the calling thread.
15. In an `async` lambda, read every register before the first suspending `await`; later code records nothing (cs 9.1).
16. `Add` and `Computed` on a disposed reactor return null (cs 2.9, 8.7). `Reaction.Dispose()` and `Reactor.Dispose()` work from any thread and twice (cs 2.17). `Reactor.Clear()` disposes the reactions and keeps the reactor usable. Registers and reactions hold each other strongly (§12.1).
17. `Scheduler.Shutdown()` runs all queued reactions and actions, ignores work arriving afterwards, disposes the scheduler's reactors, and returns when done (cs 3.8, §11.15, §11.16). `Reactive.Shutdown()` does so for every scheduler (cs 3.11). Both throw `ReactiveException` inside a reaction. Afterwards `Scheduler.Current` is null on that thread, `Add` on its reactors returns null, and queued work is dropped silently (cs 2.4, 3.6). A `CreateNew` loop ends; an attached loop keeps running (cs 3.7).
18. A thread has at most one scheduler: `CreateNew`, or `AttachToCurrent` of another type, on a thread that has one throws `ReactiveException`; `AttachToCurrent` of the same type returns the existing one (cs 3.13). `CreateNew(string name, Action initial = null)` needs a non-empty name, runs `initial` as the first message on the new thread, and returns after it finishes (cs 5.2).
19. `scheduler.Queue(Action)` and `reactor.Queue(Action)` run the action on the loop in order with the reactions; it records nothing (cs 3.3). A custom scheduler derives from `Scheduler`, is constructed on its own thread, implements `protected abstract void Schedule(Action)`, and runs reactions through `protected void Run(Reaction)` (cs 3.4).

## 4. Collections

**Pictures.** A version property records a whole-collection read and returns an immutable picture: `Values` of a set (`SetVersion<T>`), `Entries` of a dictionary (`DictionaryVersion<TKey,TValue>`) and of a multi-dictionary (`MultiDictVersion<TKey,TValue>`), `Value` of an array or list (`ReactiveArray<T>.Version`, `ReactiveList<T>.Version`). Reads on a picture record nothing (cs 12.11).

**Diff.** `current.Diff(previous)` returns the net changes from `previous` to `current` as an array of `SetChange<T>` (`Kind`, `Item`, `Previous`), `DictChange<TKey,TValue>` (`Kind`, `Key`, `Value`, `PreviousValue`), `MultiDictChange<TKey,TValue>` (`Kind`, `Key`, `Value`), or the nested `Change` of an array or list (`Kind`, `Index`, `Value`, `Previous`). `ChangeKind` is `Added`, `Removed` or `Updated`; multi-dictionaries report only `Added` and `Removed`.
- `previous` must be an earlier picture of the same collection object; a picture of another collection throws `ReactiveException`. Null counts as empty (cs 12.13, 12.42).
- Keep the last applied picture in a variable that outlives the run; coalesced writes appear as net changes.
- Set `Updated`: both pictures hold the element as different instances of a reference type. Dictionary `Updated`: the value differs.
- Array and list `Diff` works by index; a list insert in the middle appears as `Updated` at the shifted indexes plus `Added` at the tail (cs 12.30, 12.33).
- Sorted collections list changes in comparer order (cs 12.25).

**Apply.** `Apply(IEnumerable<change>)` on a set, dictionary or multi-dictionary replays changes, normally a `Diff`, with the comparer of the target (cs 12.16, 12.17, 12.43).
- Order: all `Removed`, then all `Added`, then all `Updated`, each on the contents left by the steps before.
- Strict: `Removed` or `Updated` of an absent element or key, or `Added` of a present one, throws `ReactiveException` and leaves the target unchanged. `Updated` on a multi-dictionary always throws.
- Publishes one picture, returns true when the contents changed, records no read. A null sequence throws `ArgumentNullException`.
- To mirror A into B, diff A's own pictures over time and `Apply` each diff to B.

**Writes.** On sets, dictionaries and multi-dictionaries, `Add`, `Remove` and `SetValue(k,v)` (dictionary: add or replace, as the indexer setter does) return true when the contents changed; an unchanged write publishes and triggers nothing (cs 12.6). `Set(IEnumerable<T>)` on a set and `Set(IEnumerable<KeyValuePair<TKey,TValue>>)` on a multi-dictionary make the contents equal to the sequence in one picture. Writes record no read and work from any thread (cs 12.4, 12.5).

**Reads** (cs 12.8–12.10):
- `Contains(x)` and `ContainsKey(k)` trigger only when that element or key is added or removed; replacing a dictionary value does not.
- `TryGetValue(k, out v)` and the dictionary indexer trigger on add, remove or value change of that key. The indexer throws `KeyNotFoundException` for an absent key after recording the read.
- `Values`, `Entries`, `Count`, `Keys` and enumeration trigger on every change of the contents.

**Nulls.** A set accepts a null element and a dictionary a null value; a null key throws `ArgumentNullException` (cs 12.3, 12.40).

**Multi-dictionary** (cs 12.38–12.44). A pair is a key with one value; a key is present while it holds a value. `Count` counts pairs, `KeyCount` keys. `Remove(k,v)` removes a pair, `Remove(k)` the key with all its values. `TryGetValues(k, out SetVersion<TValue>)` returns the group as a picture. `Contains(k,v)` and `TryGetValues` trigger on any change of that key's group, also of a different value.

**Array and list** (cs 12.28–12.33). An array has a fixed length, and an index is a slot; an index out of range throws `ArgumentOutOfRangeException`. A list adds `Add`, `Insert(index, item)`, `RemoveAt`, `Remove(item)`, `IndexOf`. A list indexer watches a position, not an element.

**Queue** (cs 12.34–12.37). `Push` adds at the tail and records nothing. `TryPop(out x)` returns false when empty; `Pop` throws `InvalidOperationException` when empty, after recording the read. A push triggers only when the queue was empty. Every pop that removes an element triggers, including the last, so a reaction that pops one element per run runs once more after the last. Each element is taken by exactly one pop.

## 5. WPF and WinForms

**Startup and exit.** The UI thread needs a scheduler before any reactor, `AutoNotify` or `FormsReactor` is created. A WPF window and a WinForms form need separate threads.
- WPF: `DispatcherScheduler.AttachToCurrent()` in `App.OnStartup`; `Reactive.Shutdown()` in `App.OnExit` (cs 5.3). `DispatcherScheduler.CreateNew(name, initial)` starts a separate dispatcher thread.
- WinForms: `WinFormsScheduler.AttachToCurrent()` once the message loop runs, for example in `Form.OnLoad`; in a control constructor before `Application.Run` it throws `ReactiveException` (cs 6.1). `WinFormsScheduler.CreateNew(name, initial)` starts a thread with its own message loop. Call `Reactive.Shutdown()` after `Application.Run` returns.

**AutoNotify** (cs 11). Derive the model from `AutoNotify`, construct it on the UI thread, and mark each bound property `[AutoNotify]`. `AutoNotify` is a `Reactor` and `IDisposable`. It raises `PropertyChanged` on the scheduler thread when a marked getter's value changes by `Equals`; the first value is the baseline and raises nothing (cs 11.3, 11.4). `Dispose()` stops notifications. `[Reactive]` on a parameterless `void` method makes it a reaction (`Reactor.AddReactiveMethods(object)`, called by the `AutoNotify` constructor). `[Reactive]` on a `partial` property with empty accessors is filled in as a `Register<T>` plus accessors by the analyzer assembly `Fluorine.Generators` (netstandard2.0, needs C# 13).

**ObservableCollectionConverter** (WPF, one-way `IValueConverter`). Declare it in resources and bind the reactive collection itself, as a get-only property. It accepts `ReactiveHashedSet<T>`, `ReactiveSortedSet<T>`, `ReactiveHashedDictionary<TKey,TValue>` and `ReactiveSortedDictionary<TKey,TValue>`; other types throw `InvalidOperationException`. The result follows the source on the dispatcher thread; writing to it, or `ConvertBack`, throws `InvalidOperationException`. For dictionaries, `ConverterParameter` is `DictionaryViewMode.Pairs` (default), `Keys` or `Values`, as the enum or its name.

```xml
<fluorine:ObservableCollectionConverter x:Key="ToObservableCollection"/>
<ListBox ItemsSource="{Binding Scores, Converter={StaticResource ToObservableCollection}, ConverterParameter=Keys}"/>
```

**FormsReactor** (a `Reactor`; `FormsReactor()` uses `Scheduler.Current`, `FormsReactor(Scheduler)` another). Each `Bind*` adds a reaction whose read function runs while recording; the control is assigned inside a pause. A null argument throws `ArgumentNullException`.
- One way: `BindText(Control, Func<string>)`, `BindText<T>(Control, Func<T>, TextConverter<T>)`.
- Two way: `BindText(TextBoxBase, Func<string> read, Action<string> write)`, `BindText<T>(TextBoxBase, Func<T> read, Action<T> write, TextConverter<T>)`. When `TryParse` fails, `write` is not called and the typed text stays.
- Set only: `BindVisible(Control, Func<bool>)`, `BindEnabled(Control, Func<bool>)`.
- `TextConverter<T>(Func<T,string> format, TryParseText<T> tryParse)`. `TextConverters` has `String`, `Boolean`, the integer types, `Single`, `Double`, `Decimal` (current culture) and `Int32In`, `DoubleIn` and so on taking an `IFormatProvider`.
- Dispose the `FormsReactor` before the child controls.

## 6. Common mistakes

Do this, not that:
- Read registers inside the reaction, `Computed` function or `[AutoNotify]` getter; not in an event handler or after an `await`.
- Expect effects after the queue turn: a write returns before any reaction runs, so a derived register still holds its old value right after it.
- Use `ReactiveQueue<T>` when every item must be handled; reactions see the latest state only.
- Replace stored objects with new instances; do not mutate them in place.
- Create collections with `ReactiveSet<T>.Create(...)` and `ReactiveDictionary<TKey,TValue>.Create(...)`.
- Feed `Apply` a `Diff` of the same source collection; find changes with `newer.Diff(older)` on pictures of one collection.
- Write controls inside reactions or `Queue` actions only; registers can be written from any thread, controls cannot.
- Create the scheduler first. End with `Reactive.Shutdown()`, never inside a reaction. Dispose reactors and `AutoNotify` objects with their owner.
- Attach `Reactive.UnhandledException` at startup; reaction exceptions surface only there.

## 7. Patterns

**Console app with a `ThreadScheduler`**

```csharp
using System;
using System.Threading;
using Fluorine;

class Program
{
    static void Main()
    {
        Reactive.UnhandledException += ex => Console.Error.WriteLine(ex);

        Scheduler loop = ThreadScheduler.CreateNew("loop");
        var first = new Register<string>("Ada");
        var last = new Register<string>("Lovelace");

        var reactor = new Reactor(loop);
        reactor.Add("full name", () =>
            Console.WriteLine(first.Value == "" ? "Must have a first name" : first.Value + " " + last.Value));

        Thread.Sleep(100);
        last.Value = "Byron";      // the run happens on "loop"
        first.Value = "Augusta";
        Thread.Sleep(100);

        Reactive.Shutdown();       // drains "loop", disposes reactor
    }
}
```

**WPF view model, startup and exit**

```csharp
using System.Windows;
using Fluorine;

public class PersonViewModel : AutoNotify
{
    readonly Register<string> _first = new Register<string>("Ada");
    readonly Register<string> _last = new Register<string>("Lovelace");

    [AutoNotify] public string First { get => _first.Value; set => _first.Value = value ?? ""; }
    [AutoNotify] public string Last { get => _last.Value; set => _last.Value = value ?? ""; }
    [AutoNotify] public string FullName => First + " " + Last;
}

public class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherScheduler.AttachToCurrent();               // before the view model
        new Window { DataContext = new PersonViewModel() }.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Reactive.Shutdown();
        base.OnExit(e);
    }
}
```

XAML: `<TextBox Text="{Binding First, UpdateSourceTrigger=PropertyChanged}"/>`

**WinForms form with `FormsReactor`**

```csharp
using System;
using System.Windows.Forms;
using Fluorine;

public sealed class Model
{
    public readonly Register<string> Name = new Register<string>("Ada");
    public readonly Register<int> Age = new Register<int>(36);
}

public sealed class EditorForm : Form
{
    readonly Model _model;
    readonly TextBox _name = new TextBox { Top = 10 };
    readonly TextBox _age = new TextBox { Top = 40 };
    readonly Label _status = new Label { Top = 70 };
    FormsReactor _forms;

    public EditorForm(Model model)
    {
        _model = model;
        Controls.AddRange(new Control[] { _name, _age, _status });
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        WinFormsScheduler.AttachToCurrent();      // the message loop is running now
        _forms = new FormsReactor();
        _forms.BindText(_name, () => _model.Name.Value, v => _model.Name.Value = v);
        _forms.BindText(_age, () => _model.Age.Value, v => _model.Age.Value = v, TextConverters.Int32);
        _forms.BindText(_status, () => _model.Age.Value >= 18 ? "adult" : "minor");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _forms?.Dispose();         // before the child controls
        base.Dispose(disposing);
    }

    [STAThread]
    static void Main()
    {
        Application.Run(new EditorForm(new Model()));
        Reactive.Shutdown();
    }
}
```

**Computed value**

```csharp
var count = new Register<int>();
var isEmpty = new Register<bool>(true);
reactor.Computed(isEmpty, () => count.Value == 0);
reactor.Add(() => hint.Visible = isEmpty.Value);   // runs only when isEmpty changes
```

**Mirror a set with `Diff` and `Apply`**

```csharp
var source = ReactiveSet<string>.Create();
var mirror = ReactiveSet<string>.Create(preferSorting: true);
SetVersion<string> seen = null;                      // outlives the runs

reactor.Add(() =>
{
    SetVersion<string> current = source.Values;      // whole-set read
    mirror.Apply(current.Diff(seen));                // null seen counts as empty
    seen = current;
});

source.Set(new[] { "Ada", "Byron" });                // mirror follows
```

**Queue consumer**

```csharp
var jobs = new ReactiveQueue<string>();
reactor.Add("worker", () =>
{
    while (jobs.TryPop(out string job))
        Console.WriteLine("handling " + job);
});

jobs.Push("a");                                      // any thread
jobs.Push("b");
```

## 8. Exceptions

`ReactiveException` (cs 10) is thrown to the caller and not logged:

| Case | Thrown by | Rule |
|---|---|---|
| Reactor on a thread without a scheduler; null scheduler | `Reactor()`, `Reactor(Scheduler)` | cs 2.2, 2.3 |
| `ContinueRecording()` at pause count zero | `Reaction.ContinueRecording()` | cs 2.20 |
| Shutdown from inside a reaction | `Scheduler.Shutdown()`, `Reactive.Shutdown()` | cs 3.8, 3.11 |
| Second scheduler on a thread | `CreateNew`, `AttachToCurrent` of another type | cs 3.13 |
| Reaction started while another runs on the thread | nested pump | cs 3.16 |
| Null or empty thread name | `CreateNew` of `ThreadScheduler`, `DispatcherScheduler`, `WinFormsScheduler` | cs 4.2, 5.2 |
| No WinForms context | `WinFormsScheduler.AttachToCurrent()` | cs 6.1 |
| `Diff` against a picture of another collection | `Diff` of set, dictionary, multi-dictionary | cs 12.13, 12.42 |
| `Apply` step that does not fit; `Updated` on a multi-dictionary | `Apply` | cs 12.16, 12.17, 12.43 |
| Null instance | `Reactor.AddReactiveMethods` | |

Other exceptions keep their type: `ArgumentNullException` (null sequence for `Set` or `Apply`, null key, null `FormsReactor.Bind*` argument); `KeyNotFoundException` (indexer of a dictionary or its picture, absent key); `ArgumentOutOfRangeException` (array or list index, negative array length); `InvalidOperationException` (`ReactiveQueue.Pop` when empty; `ObservableCollectionConverter` with an unsupported type, a write to its collection, or `ConvertBack`); `ArgumentException` (a `ConverterParameter` string naming no `DictionaryViewMode`).

## 9. Where to look

Authority: `spec/semantics.md` (§3 equality, 4 run guarantee, 5 consistency, 6 cycles, 7 trigger protocol, 8 exceptions, 9 pause, 10 execution, 11 scheduling and shutdown, 12 lifetimes, 15 logging) and `spec/semantics-cs.md` (1 registers, 2 reactors and reactions, 3 schedulers, 4 thread, 5 WPF, 6 WinForms, 7 logging, 8 computed, 9 async, 10 errors, 11 AutoNotify, 12 collections: 12.1–12.27 sets and dictionaries, 12.28–12.33 array and list, 12.34–12.37 queue, 12.38–12.45 multi-dictionary). `docs/topics/` has one page per subject. Every public member has an XML doc comment in the shipped `Fluorine*.xml` (reads, triggers, exceptions, spec section).
