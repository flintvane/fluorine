[← Reactive lists](reactive-lists.md) · [Topics](../index.md) · [Derived values, self-writes and cycles →](derived-values.md)

# 19. Reactive queues

`ReactiveQueue<T>` is a double-ended queue of elements. It is used first in, first out by default: `PushBack` adds at the tail, and `PopFront` and `TryPopFront` take from the head. `PushFront` adds at the head, and `PopBack` and `TryPopBack` take from the tail. `Count` is the number of elements, and `Clear` removes them all. Elements are taken, not held as a picture.

`ReactiveQueue<T>` derives from `Register`. Creating one does not need a scheduler. All its members can be called from any thread.

## Creating a queue

```csharp
var empty = new ReactiveQueue<int>();
var seeds = new ReactiveQueue<int>(new[] { 1, 1, 2 });
```

- `new ReactiveQueue<T>()` starts empty.
- The constructor that takes `IEnumerable<T>` stores those items in order. Duplicates stay, and the same instance can sit in the queue more than once. A null sequence throws `ArgumentNullException`.
- A null element is stored when `T` can be null.

The constructors store the items without triggering reactions. Elements are not compared: an equal value is another element ([Equality](equality.md)).

## PushBack, PopFront and TryPopFront

```csharp
queue.PushBack("Ada");
var first = queue.PopFront();
if (queue.TryPopFront(out var next))
    work(next);
```

With `PushBack` and `PopFront` the order is first in, first out. `TryPopFront` returns `false` when the queue is empty and sets the out value to `default(T)`. A stored `0` is a successful pop: `false` means empty. `PopFront` on an empty queue throws `InvalidOperationException` with the message `The queue is empty.`

## Both ends

`PushFront` adds at the head, so the element is taken before the ones already queued. `PopBack` and `TryPopBack` take from the tail and follow the same rules as `PopFront` and `TryPopFront`: `TryPopBack` returns `false` on an empty queue, and `PopBack` throws `InvalidOperationException`.

```csharp
var jobs = new ReactiveQueue<string>();
jobs.PushBack("report");
jobs.PushBack("backup");
jobs.PushFront("urgent");      // head: urgent, report, backup

var next = jobs.PopFront();          // "urgent"
var last = jobs.PopBack();      // "backup"
```

### Last in, first out

`PushBack` together with `PopBack` gives a stack: the element added last is taken first.

```csharp
var undo = new ReactiveQueue<string>();
undo.PushBack("typed a");
undo.PushBack("typed b");
undo.PushBack("deleted line");

reactor.Add(() =>
{
    if (undo.TryPopBack(out var step))
        Revert(step);           // "deleted line", then "typed b", then "typed a"
});
```

The reaction takes one element per run. Each pop at the tail triggers the next run, and one more run finds the queue empty.

## Count and Clear

`Count` is the number of elements. It records a read on the number of elements, and every write that changes the number triggers it.

```csharp
reactor.Add(() => statusText.Text = queue.Count + " jobs waiting");
```

`Clear` removes every element and records nothing. Clearing a non-empty queue triggers both ends and `Count`. Clearing an empty queue triggers nothing.

## Each end is a dependency

`PopFront` and `TryPopFront` record a read on whether a new element is available at the head, including when the queue is empty. `PopBack` and `TryPopBack` record the same read at the tail. `PushBack`, `PushFront` and `Clear` record nothing.

A write triggers the reads at an end when that end changes: an element is added or taken at that end, or the queue becomes non-empty or empty. Each end wakes only its own readers.

- A push triggers the head only when the queue was empty, because that element is then the new head. A push behind an existing head does not trigger it. The later element is delivered when a pop uncovers it. A push always triggers the tail.
- `PushFront` always triggers the head. It triggers the tail only when the queue was empty.
- Every pop at the head triggers the head, including the pop that empties the queue. Every pop at the tail triggers the tail in the same way.
- A pop that empties the queue also triggers the other end.
- Every write that changes the number of elements triggers `Count`.

A reaction that pops one element per run therefore takes buffered elements one per run and runs once more after the last, when `TryPopFront` returns false:

```csharp
var queue = new ReactiveQueue<string>(new[] { "Ada", "Byron" });
var seen = new List<string>();

reactor.Add(() =>
{
    if (queue.TryPopFront(out var name))
        seen.Add(name);
});
```

The first run takes `"Ada"` and is scheduled again because `"Byron"` is now at the head. The second run takes `"Byron"` and is scheduled again because the queue is now empty. The third run sees `TryPopFront` return false. Nothing further is queued.

A reaction that drains the queue in one run takes every element present in that run. Those pops trigger, including the last, so one follow-up run finds the queue empty. Triggers coalesce, so the follow-up is one run:

```csharp
reactor.Add(() =>
{
    while (queue.TryPopFront(out var name))
        seen.Add(name);
});
```

A later `PushBack` of several items does the same again: one draining run, then one empty follow-up.

A run that calls none of `PopFront`, `TryPopFront`, `PopBack` or `TryPopBack` drops the watch at the ends, and later pushes do not wake it. The items stay in order. A run that does not read `Count` drops the watch on `Count` in the same way. `Reaction.Pause` around a pop still takes the element and does not subscribe ([Pausing](pausing.md)).

`PopFront` or `PopBack` on an empty queue subscribes and then throws. Inside a reaction the exception reaches `Reactive.UnhandledException` as `InvalidOperationException` ([Errors and logging](errors-and-logging.md)). A later push reruns the reaction, and the pop returns that element.

Order inside one run follows the same rules. A `TryPopFront` that finds the queue empty subscribes first; a `PushBack` in that run then sees a listener and schedules a follow-up, which takes the element. A `PushBack` before any pop in that run notifies nobody, because `PushBack` itself does not subscribe; if the same run then pops the element, that pop still triggers, and a follow-up run finds the queue empty.

## Each element is taken once

Each element is taken by exactly one pop, at either end, from a reaction or from outside one. Pushes from one thread keep their order. Which of several popping reactions takes which element is not specified.

---

*The queue follows cs 12.34–12.37. Recording follows §7.1. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Reactive lists](reactive-lists.md) · [Topics](../index.md) · [Derived values, self-writes and cycles →](derived-values.md)
