[← Equality: what counts as a change](equality.md) · [Topics](../index.md) · [Schedulers →](schedulers.md)

# 7. Reactors and lifetimes

A reactor owns a group of reactions. Disposing it stops all of them.

## Creating a reactor

```csharp
var reactor = new Reactor();                 // this thread's scheduler, kept alive
var worker  = new Reactor(backgroundLoop);   // an explicit scheduler, also kept alive
var loose   = new Reactor(keepAlive: false); // collected when nothing references it
reactor.Name = "customer view";
```

- `Reactor()` captures `Scheduler.Current`. When the calling thread has no scheduler, it uses `Scheduler.Default`.
- `Reactor(Scheduler)` uses the scheduler you pass. When that scheduler is `null`, it uses `Scheduler.Default`.
- A reactor throws `ReactiveException` only when the scheduler it would use and `Scheduler.Default` are both `null`. `Scheduler.Default` starts as `null`; see [Schedulers](schedulers.md).
- Those two keep the reactor alive. `Reactor(bool keepAlive)` and `Reactor(Scheduler, bool keepAlive)` are the same, and choose whether the scheduler keeps the reactor alive. With `keepAlive: false` the scheduler holds the reactor weakly.
- All reactions of a reactor run on its scheduler. Reactions for another loop go into another reactor.

## Ownership

Lifetimes are explicit. The typical owner is the object whose state the reactions keep up to date:

```csharp
class CustomerView : IDisposable
{
    readonly Reactor reactor = new Reactor();

    public CustomerView(Customer customer, Label name, Label balance)
    {
        reactor.Add(() => name.Text = customer.Name.Value);
        reactor.Add(() => balance.Text = customer.Balance.Value.ToString("C"));
    }

    public void Dispose() => reactor.Dispose();
}
```

Registers and reactions refer to each other strongly. A reaction lives until it, or its reactor, is disposed.

Whether the scheduler keeps a reactor alive is fixed when the reactor is created. `Reactor()` and `Reactor(Scheduler)` keep the reactor alive until it is disposed or the scheduler shuts down. `Reactor(bool keepAlive)` and `Reactor(Scheduler, bool keepAlive)` take the choice: with `keepAlive: false` the scheduler holds the reactor weakly, so the reactor lives only as long as its owner or the registers its reactions read still reference it, and it can be collected without being disposed. Queued runs of its reactions, immediate or timed, do not keep the reactor alive; if the reactor is collected before a queued run starts, that run does not happen. A shutdown disposes the reactors that are still alive.

An `AutoNotify` object is created with `keepAlive: false`, so it needs no `Dispose` to be freed. A plain `Reactor` lives until `Dispose` or shutdown unless it is created with `keepAlive: false`. A `FormsReactor` has only the constructors without `keepAlive`, so the scheduler keeps it alive. `Dispose` is how to stop a reaction early.

`Reactor` and `Reaction` implement `IDisposable`, so an owner can hold them in a `using` block or dispose them with its own `Dispose()`.

## What disposal does

Disposing a reaction removes all its subscriptions, and its lambda never executes again:

- a run that is queued but not started does not execute the lambda;
- later triggers have no effect;
- a run in progress completes, and causes no further run;
- disposing from another thread, from inside the reaction itself, or twice, is fine.

Disposing a reactor disposes every reaction in it. Disposing a single reaction removes it from its reactor.

## A disposed reactor

`Add` on a disposed reactor creates nothing and returns `null`. This is not an error; it can happen when an add coincides with a shutdown. `Queue(Action)` on a disposed reactor does nothing. A reactor created on a scheduler that is shutting down behaves as a disposed reactor.

## Marked methods

`Reactor.AddReactiveMethods(instance)` adds a reaction for each parameterless void instance method marked `[Reactive]` on that object. The first run is queued. A virtual method is one reaction (the override on the instance runs); a method declared with `new` is a separate reaction.

```csharp
reactor.AddReactiveMethods(watcher);
```

`AutoNotify` does this for `this` in its constructor. The full rules, and the other use of `[Reactive]` on partial properties, are in [The Reactive attribute and the source generator](reactive-attribute.md).

## Waiting for a condition

`Reactor.When(Func<bool> func, Action a)` waits until `func` returns true, then runs `a` once:

```csharp
var loaded = new Register<bool>(false);
var items = new Register<int>(0);

reactor.When(() => loaded.Value && items.Value > 0, () => Console.WriteLine("ready"));

loaded.Value = true;   // still waiting
items.Value = 3;       // "ready" is written once, on the next turn
```

`When` adds one reaction that checks the condition. Its first check is queued on the reactor's scheduler, like `Add`, so it never runs inline, and even a condition that already holds runs `a` on a later turn. While `func` returns false, the registers it read stay dependencies, and a later change checks again. The dependencies follow the reads of each check.

Once `func` returns true, the waiting reaction is disposed before `a` runs, so later changes do not run `func` or `a` again. `a` runs with recording paused, so registers it reads do not become dependencies. A `null` action runs nothing.

`When` returns no reaction. The waiting reaction belongs to the reactor, so `reactor.Dispose()` or `reactor.Clear()` cancels a wait that has not fired yet. On a disposed reactor, or once its scheduler is shutting down, `When` creates nothing.

An exception from `func` is reported like any reaction exception, and the wait continues. An exception from `a` is reported the same way; by then the waiting reaction is already discarded.

## Queueing work through a reactor

```csharp
reactor.Queue(() => statusBar.Text = "Saved");
```

`Reactor.Queue(Action)` runs the action on the reactor's scheduler. It is ordinary work: it records no reads. See [Schedulers](schedulers.md).

*Elsewhere: the same scenario in MobX, Vue, Solid, Knockout, Tracker, SignalsDotnet and Rx.NET: [Side by side: Dispose](side-by-side/dispose.md).*

[← Equality: what counts as a change](equality.md) · [Topics](../index.md) · [Schedulers →](schedulers.md)
