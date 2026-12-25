[← Threads and consistency](threads-and-consistency.md) · [Topics](../index.md) · [Signal registers and shadow registers →](signal-registers.md)

# 10. Pausing: reads that do not subscribe

Sometimes a reaction must read a register without depending on it. Pausing makes reads inside a scope untracked (§9).

## The three shapes

```csharp
// A using block
using (Reaction.Pause())
{
    log.Write("selected: " + selected.Value);   // not a dependency
}

// An action
Reaction.Pause(() => RaiseSelectionChanged());

// A function with a result
int limit = Reaction.Pause(() => maxItems.Value);
```

`Pause()` pauses recording and returns `Reaction.PauseScope`, a struct that implements `IDisposable` and continues recording when disposed; as a struct, a `using` block costs no allocation. `Pause(Action)` and `Pause<T>(Func<T>)` pause, call the delegate and continue in a `finally` block, also when the delegate throws (cs 2.24). Pauses nest (§9.2).

## A typical use

Raising UI events from inside a reaction can trigger layout code that reads many registers. Without a pause, the reaction would depend on all of them (§9.1):

```csharp
reactor.Add(() =>
{
    var items = filteredItems.Value;              // the real dependency
    Reaction.Pause(() => listBox.DataSource = items); // layout reads stay untracked
});
```

## Precise rules

- A paused read does not subscribe, and does not keep an existing subscription alive. A register read *only* inside a pause during a run is unsubscribed after that run (§7.3a, §9.2a).
- A register read both normally and paused in one run stays a dependency.
- Triggering cannot be paused: writes inside a pause trigger as usual (§6.3).

## Scopes and the end of a run

Pausing is scoped through `Reaction.Pause`; there are no separate calls to start and end a pause (cs 2.19).

- Disposing a `PauseScope` continues recording. It does nothing when no reaction was running, or the running reaction was already paused, when `Pause()` returned the scope, so `using (Reaction.Pause())` works in both cases. Disposing a scope more than once has no further effect (cs 2.24).
- A pause belongs to the running reaction. Outside a running reaction, pausing has no effect, and `Pause(Action)` and `Pause<T>(Func<T>)` simply call the delegate (cs 2.21).
- A pause that is not ended ends with the running reaction, so a `PauseScope` that is never disposed never leaves a later reaction paused (§9.3, cs 2.23).

## Checking the state

`Reaction.IsRecording` is `true` when a reaction is running on this thread and is not paused, that is, when a read would be recorded now (cs 2.22). `Reaction.Current` returns the running reaction, paused or not (cs 2.18).

*Elsewhere: the same scenario in MobX, Vue, Solid, Knockout, Tracker, SignalsDotnet and Rx.NET: [Side by side: Untracked reads](side-by-side/untracked-reads.md).*

---

*Spec references: §6.3, §7.3a, §9; cs 2.18-2.24. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Threads and consistency](threads-and-consistency.md) · [Topics](../index.md) · [Signal registers and shadow registers →](signal-registers.md)
