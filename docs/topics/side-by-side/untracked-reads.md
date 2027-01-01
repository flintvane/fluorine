[← Coalesced runs](coalesced-runs.md) · [Side by side](index.md) · [Derived values and self-writes →](derived-and-self-writes.md)

# Side by side: Untracked reads

The scenario: a reaction reads `a` normally and `b` untracked. Then `b` is written, then `a`.

**Fluorine for JavaScript**

```js
reactor.add(() => {
  const av = a.value;
  const bv = Reaction.pause(() => b.value);
  console.log(`a=${av} b=${bv}`);
});
```

`Reaction.pause()` with no arguments returns a scope whose `dispose()` resumes recording ([Reactors, reactions and pausing](../../js/reactors-and-reactions.md)).

**Fluorine for C#**

```csharp
reactor.Add(() =>
{
    int av = a.Value;
    int bv = Reaction.Pause(() => b.Value);
    Console.WriteLine($"a={av} b={bv}");
});
```

See [Pausing](../pausing.md) for the `using` and `Action` forms.

**The others**[^versions]

| Framework | Untracked read |
|---|---|
| MobX | `untracked(fn)` |
| Vue | `pauseTracking()` / `resetTracking()` |
| Solid | `untrack(fn)` |
| Knockout | `obs.peek()`, `ko.ignoreDependencies(fn)` |
| Tracker | `Tracker.nonreactive(fn)` |
| SignalsDotnet | `Signal.Untracked(fn)`, `signal.UntrackedValue` |
| Rx.NET | `WithLatestFrom(b)`, `BehaviorSubject.Value` |

**Observed**

In every framework, the write to `b` caused no run, and the following write to `a` caused one run that showed the current `b`. This is the same outcome as a Fluorine pause.

[← Coalesced runs](coalesced-runs.md) · [Side by side](index.md) · [Derived values and self-writes →](derived-and-self-writes.md)

[^versions]: Demos run on 2026-10-19 (Node 20.19.2, .NET SDK 8.0.426): MobX 7.0.6, `@vue/reactivity` 3.5.44 (reactivity package only), Solid 1.9.17 (client build), Knockout 3.5.3, Meteor Tracker from `meteor-standalone-tracker` 1.0.97 (an unofficial 2022 republish of an older Tracker; the demos add a small `Var` on `Tracker.Dependency` with `===` equality), SignalsDotnet 3.4.1, System.Reactive 7.0.0. Sources and outputs: `research/side-by-side/` in the Fluorine workspace.

## Fluorine (Java)

```java
import org.fluorine.*;

public class UntrackedReadsDemo {
    public static void main(String[] args) {
        Scheduler scheduler = new Scheduler("demo");
        Register<Integer> a = new Register<>(1);
        Register<Integer> b = new Register<>(10);

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add(() -> {
                int av = a.value();
                int bv = Reaction.pause(b::value);
                System.out.println("a=" + av + " b=" + bv);
            });
            scheduler.run(() -> {});

            b.setValue(20); // untracked: no run
            scheduler.run(() -> {});
            a.setValue(2);  // tracked: runs and sees b=20
            scheduler.run(() -> {});
        } finally {
            scheduler.shutdown();
            scheduler.waitFinished();
        }
    }
}
```

Output:

```text
a=1 b=10
a=2 b=20
```
