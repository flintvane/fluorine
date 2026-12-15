[← Your first reaction](first-reaction.md) · [Topics](../index.md) · [Reactions and dependencies →](reactions.md)

# 3. Registers

A register holds one piece of program state and remembers which reactions read it.

## Creating a register

```csharp
var count = new Register<int>();          // holds default(int), which is 0
var title = new Register<string>("Home"); // holds "Home"
```

- The empty constructor stores `default(T)` (cs 1.6).
- The constructor with a value stores it without triggering anything (cs 1.7).

## Reading and writing

`Value` is a property (cs 1.8).

```csharp
title.Value = "Settings";   // a write
string t = title.Value;     // a read
```

- **Reading** inside a reaction subscribes that reaction to the register, before the value is returned (§7.1). Outside a reaction, a read just returns the value.
- **Writing** compares the new value with the stored one. When they differ, the new value is stored and then every subscribed reaction is triggered (§7.2). When they are equal, nothing happens ([Equality](equality.md)).

Both can be done from any thread (cs 1.13).

## SetValue: knowing whether a write changed something

```csharp
bool changed = title.SetValue("Settings");
```

`SetValue` writes exactly like the setter and returns `true` when the value changed (cs 1.14).

A second overload also returns the previous value:

```csharp
var image = new Register<Bitmap>();

Bitmap old;
if (image.SetValue(LoadBitmap(path), out old) && old != null)
    old.Dispose();
```

`oldValue` is set also when the method returns `false`. `SetValue` records no read, so `oldValue` is meant for releasing the old value, and not for decisions inside a reaction (cs 1.15).

## Names

```csharp
title.Name = "page title";
```

`Name` is a settable property used in logs and debugging (cs 1.9). The name is always kept (cs 1.10).

## Deriving from a register

`Register<T>` can be inherited. `Value`, `RecordRead()` and `TriggerReactions()` keep their behaviour. The backing value is the protected property `StoredValue`, available to inheritors that specialize further (cs 1.11, 1.12). It is read and written without tearing; it records no read and triggers nothing.

## Registers without a value

`Register` (without a type argument, created with `new Register()`) is the base class: a register that only remembers its readers and can be triggered. It is covered in [Signal registers and shadow registers](signal-registers.md).

`ReactiveSet<T>` is a set built on that base: add and remove members, react when one appears or disappears, and keep an immutable picture to compare later. Create one with `ReactiveSet<T>.Create`. The two kinds are `ReactiveHashedSet<T>` and `ReactiveSortedSet<T>` ([Reactive sets](reactive-sets.md)).

`ReactiveDictionary<TKey, TValue>` is a dictionary built on that base: a `ReactiveHashedDictionary<TKey, TValue>` or a `ReactiveSortedDictionary<TKey, TValue>`, created with `ReactiveDictionary<TKey, TValue>.Create`. Add, replace and remove entries, react to one key or to the whole picture, and keep an immutable picture to compare later ([Reactive dictionaries](reactive-dictionaries.md)).

`ReactiveSortedSet<T>` and `ReactiveSortedDictionary<TKey, TValue>` are the same idea, kept in comparer order. Create a sorted set with `ReactiveSet<T>.Create(preferSorting: true)`, and a sorted dictionary with `ReactiveDictionary<TKey, TValue>.Create(preferSorting: true)` ([Reactive sorted sets](reactive-sorted-sets.md), [Reactive sorted dictionaries](reactive-sorted-dictionaries.md)).

`ReactiveMultiDictionary<TKey, TValue>` is built on that base too. It holds a set of values for each key, created with `ReactiveMultiDictionary<TKey, TValue>.Create`, and `Entries` is the picture of its pairs that you `Diff` ([Reactive multi-dictionaries](reactive-multi-dictionaries.md)).

`ReactiveArray<T>` is a fixed-length sequence of slots ([Reactive arrays](reactive-arrays.md)). `ReactiveList<T>` is a variable-length sequence: insert and delete shift later positions, and `Contains` follows whether a value occurs at least once ([Reactive lists](reactive-lists.md)). `ReactiveQueue<T>` is a double-ended queue, first in, first out by default: `PushBack` adds at the tail, `PushFront` adds at the head, `PopFront` and `TryPopFront` take from the head, and `PopBack` and `TryPopBack` take from the tail ([Reactive queues](reactive-queues.md)).

---

*Spec references: §3.1a, §7, §12.8; cs 1.1-1.15. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Your first reaction](first-reaction.md) · [Topics](../index.md) · [Reactions and dependencies →](reactions.md)
