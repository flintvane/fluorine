[← Reactions and dependencies](reactions.md) · [Topics](../index.md) · [Equality: what counts as a change →](equality.md)

# 5. When reactions run

A change does not run a reaction. It **queues** a run on the reaction's scheduler, and the scheduler runs it after its current work.

## Coalescing

A reaction that is already waiting for a run is not queued again.

```csharp
// On a worker thread, in quick succession:
x.Value = 1;
x.Value = 2;
x.Value = 3;
```

A reaction reading `x` runs once and sees `3`. Any number of triggers before a run starts give exactly one run. A trigger that arrives while the run is in progress queues one further run.

## The run guarantee

After the last change of a register, every reaction that read it runs at least once. Intermediate values may be skipped. So a reaction always ends up having seen the final state, which is what UI code and derived values need.

## Order

Queued reactions run first come, first served. Because runs coalesce, a reaction's place in the queue comes from its *first* pending trigger. A reaction that triggers itself during its run goes to the end of the queue. Two reactions on the same scheduler never run at the same time, and one never runs inside another.

## Start-up on the same loop

When you create a reaction on its own loop, your current code finishes before the new reaction's first run. Initialization can therefore be written in any order:

```csharp
// Running on the UI loop:
reactor.Add(() => total.Text = (price.Value * amount.Value).ToString());
price.Value = 12;
amount.Value = 3;
// The first run happens after this method returns and sees 12 and 3.
```

A reaction created on *another* loop may start while your code is still running.

## Triggering by hand

```csharp
r.Trigger();   // queue a run of this reaction
```

`Reaction.Trigger()` queues a run and returns immediately. Triggering a register by hand is covered in [Signal registers](signal-registers.md). A reaction can also be triggered for a later time, or held back for a while ([Timed runs](timed-runs.md)).

Triggering and queueing raise no exceptions of their own. When a loop no longer accepts work, the run is dropped silently. Exceptions from the platform underneath a scheduler propagate.

## Liveness

A queued reaction always gets its run, and a scheduler gives other work of its loop (such as UI messages) its turn as well.

*Elsewhere: the same scenario in MobX, Vue, Solid, Knockout, Tracker, SignalsDotnet and Rx.NET: [Side by side: Coalesced runs](side-by-side/coalesced-runs.md).*

[← Reactions and dependencies](reactions.md) · [Topics](../index.md) · [Equality: what counts as a change →](equality.md)
