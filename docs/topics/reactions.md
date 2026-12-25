[← Registers](registers.md) · [Topics](../index.md) · [When reactions run →](when-reactions-run.md)

# 4. Reactions and dependencies

A reaction is a piece of code that runs again whenever a register it read has changed.

## Creating a reaction

Reactions are created through a reactor:

```csharp
Reaction r = reactor.Add(() => statusLabel.Text = status.Value);
Reaction n = reactor.Add("status label", () => statusLabel.Text = status.Value);
```

`Add` returns the `Reaction` and queues its first run on the reactor's scheduler. The first run always goes through the queue, also when you call `Add` on the scheduler's own thread. The lambda is fixed at creation.

## How dependencies are found

Every read during a run is recorded. Before each run, the reaction marks all registers it read last time as candidates for removal. A read of such a register keeps it; a read of a new register subscribes it at once. After the run, the registers still marked are unsubscribed.

The result: **the dependencies of a reaction are exactly the registers its last run read.**

```csharp
reactor.Add(() =>
{
    if (showDetails.Value)
        details.Text = selected.Value.Description;
    else
        details.Text = "";
});
```

| `showDetails` | Registers read | A write to `selected` ... |
|---|---|---|
| `true` | `showDetails`, `selected` | runs the reaction |
| `false` | `showDetails` | runs nothing |

A branch that is no longer taken stops causing runs; a branch that is taken again subscribes again.

## A run is an ordinary call

A run is a plain synchronous call: it starts, does its work, and ends. Inside, the lambda can read and write registers at any point. Writes take effect immediately, and the reaction sees its own writes at once.

The same lambda may also be called directly, outside a reaction. Then it is an ordinary call and nothing is recorded.

## Which reaction is running

`Reaction.Current` returns the reaction running on the calling thread, or `null`. Reads are always attributed to the reaction running on the *reading* thread. Code you hand to another thread does not subscribe your reaction.

## Next

How and when the runs happen is the subject of [When reactions run](when-reactions-run.md).

*Elsewhere: the same scenario in MobX, Vue, Solid, Knockout, Tracker, SignalsDotnet and Rx.NET: [Side by side: Dynamic dependencies](side-by-side/dynamic-dependencies.md).*

[← Registers](registers.md) · [Topics](../index.md) · [When reactions run →](when-reactions-run.md)
