[← The Reactive attribute and the source generator](reactive-attribute.md) · [Topics](../index.md) · [Synchronous calls →](synchronous-calls.md)

# 19. Timed runs

A reaction normally runs in its turn on the scheduler soon after it is triggered. Timed runs add time to that: a reaction can be triggered for a later time, a reaction can be held back for a while, and an action can be queued to run after a delay.

`ThreadScheduler`, `PooledScheduler` and `DispatcherScheduler` honour timed scheduling: they run `Trigger(TimeSpan)`, `Suspend(TimeSpan)` and `Queue(TimeSpan, Action)` at the times given. `PooledScheduler` waits for a delayed item on a `Timer`, so no pool thread is held while the item waits. `DispatcherScheduler` waits on a `DispatcherTimer`, so it holds nothing on the dispatcher while the item waits. The scheduler that Blazor WebAssembly registers is a pooled scheduler, so it honours timed scheduling as well. `WinFormsScheduler` and the Blazor circuit scheduler (Interactive Server) run delayed items immediately and ignore suspensions.

By default a reaction has no delay and no suspension (§16.1). Timing decides only when a reaction may run. It does not change what counts as a trigger: a trigger during a suspension is still a trigger, and a reaction that was triggered runs once it is allowed to (§16.2).

## Triggering for a later time: `Trigger(TimeSpan)`

```csharp
reaction.Trigger(TimeSpan.FromSeconds(2));   // runs in two seconds, unless triggered sooner
```

`Reaction.Trigger(TimeSpan ts = default)` triggers the reaction for a future time, `ts` from now. The reaction is queued at once, with that time as its start time, and does not run before then (cs 2.26). `Trigger()` is the same call with no delay.

If the reaction is triggered again before that time, by a register, by `Trigger()` or by another `Trigger(TimeSpan)`, its start time becomes the earliest of now and the delays given, and it runs once (cs 2.27). A register write or a plain `Trigger()` therefore moves the start to now, and the reaction runs in its turn on the scheduler. If nobody changes its start time, it stays queued until the future time and then runs once (§16.7).

Future triggers coalesce like ordinary triggers. Several of them lead to one run, at the earliest of their times (§16.8). A reaction is queued at most once, so a future trigger never puts it in the queue a second time.

## Holding a reaction back: `Suspend(TimeSpan)`

```csharp
reaction.Suspend(TimeSpan.FromSeconds(5));   // no run of this reaction for five seconds
```

`Reaction.Suspend(TimeSpan duration)` suspends the reaction for `duration`. While it is suspended, the scheduler does not run it, whether or not it is queued. It stays subscribed as usual (cs 2.28). Suspending does not queue the reaction.

When the suspension ends, a reaction that is queued runs once, in its turn on the scheduler. A reaction that is not queued does not run (cs 2.29).

A new suspension ends at the later of its own end and the end of the current suspension. A shorter suspension never shortens an existing one. A suspension that has ended is forgotten, and a later suspension starts from the moment it is requested (cs 2.30).

A reaction that is queued while it is suspended, whether by an ordinary trigger or by a future trigger, does not run before the suspension ends (§16.6). When a reaction has both a future start time and a suspension, it runs at the later of the two.

`Trigger()`, `Trigger(TimeSpan)` and `Suspend(TimeSpan)` can be called from any thread, also from inside the reaction itself. On a disposed reaction they do nothing (cs 2.31).

## From inside a reaction: `RunAfter` and `RunNotBefore`

A reaction often sets its own timing during its run. Two static methods do that for the reaction that is running:

```csharp
Reaction.RunAfter(TimeSpan.FromSeconds(5));      // run this reaction again in five seconds
Reaction.RunNotBefore(TimeSpan.FromSeconds(5));  // hold this reaction back for five seconds
```

`Reaction.RunAfter(TimeSpan ts = default)` calls `Trigger(ts)` on the running reaction, and `Reaction.RunNotBefore(TimeSpan ts)` calls `Suspend(ts)` on it. Outside a running reaction, `Reaction.Current` is null and both calls do nothing.

The two calls pull in opposite directions, so they suit opposite jobs:

| | `RunAfter(ts)`: permissive | `RunNotBefore(ts)`: prohibitive |
|---|---|---|
| What it does | Queues the next run, `ts` from now | Holds the reaction back for `ts` |
| Does it cause a run? | Yes. The reaction runs again even when nothing changes | No. The reaction runs again only when something triggers it |
| An ordinary trigger before `ts` | Moves the start to now, so the reaction runs at once | Is remembered, and the reaction runs when the hold ends |
| Several calls | The earliest time wins | The latest end wins |
| The time is | A latest time: the reaction runs again no later than `ts` after the call | An earliest time: the reaction runs again no sooner than `ts` after the call |
| Typical use | Refresh regularly, and sooner when something asks | Update at most once per interval |

`RunAfter` is permissive: it proposes a run and lets any other trigger bring that run forward. `RunNotBefore` is prohibitive: it forbids a run until its time has passed, whatever triggers arrive.

The two combine. A reaction that calls both has its next run queued by `RunAfter` and held back by `RunNotBefore`, so it runs at the later of the two times. For example, `RunAfter(1 minute)` together with `RunNotBefore(5 seconds)` refreshes once a minute, and a trigger that arrives in between runs it, but no sooner than five seconds after the last run.

## TimingDemo: the two approaches side by side

`demos/TimingDemo` is a small WPF window with two counters and a **Fetch** button. The window attaches a `DispatcherScheduler`, which honours timed runs. Both counters show the seconds since the window started, and both reactions read `Clicks`, which the button increases. The reactions differ only in the timing call they make.

```csharp
public partial class TimingData : AutoNotify
{
    [Reactive] public partial int Seconds { get; set; }
    [Reactive] public partial int Seconds2 { get; set; }
    [Reactive] public partial int Clicks { get; set; }

    [Reactive]
    public void IncreaseSeconds()
    {
        Reaction.RunAfter(TimeSpan.FromSeconds(5));
        _ = Clicks;
        Seconds = (int)((Scheduler.Now - startedAt) / 1000);
    }

    [Reactive]
    public void IncreaseSeconds2()
    {
        Reaction.RunNotBefore(TimeSpan.FromSeconds(5));
        _ = Clicks;
        Seconds2 = (int)((Scheduler.Now - startedAt) / 1000);
    }

    private long startedAt;

    internal TimingData()
    {
        startedAt = Scheduler.Now;
    }
}
```

The `[Reactive]` methods are reactions ([The Reactive attribute](reactive-attribute.md)). Each runs once when the model is created, and again when `Clicks` changes.

**The first counter, permissive.** `IncreaseSeconds` calls `RunAfter(5 seconds)` on every run, so each run queues the next one five seconds later. Left alone, the counter updates every five seconds. A click on **Fetch** changes `Clicks`, which triggers the reaction and moves its start to now, so the counter updates at once. That run calls `RunAfter` again, and the five-second rhythm starts over from there. The reaction runs at least every five seconds, and sooner whenever the button asks.

**The second counter, prohibitive.** `IncreaseSeconds2` calls `RunNotBefore(5 seconds)` on every run, which holds the reaction back for five seconds. It queues no next run, so without a click the counter stays as it is. A click while the hold lasts is remembered, and the counter updates when the hold ends. A click after the hold has ended updates the counter at once. The reaction runs at most once every five seconds, however often the button is clicked.

| Time | First counter (`RunAfter`) | Second counter (`RunNotBefore`) |
|---|---|---|
| 0 s | Runs at creation, shows 0, next run queued for 5 s | Runs at creation, shows 0, held back until 5 s |
| 2 s, **Fetch** clicked | Runs at once, shows 2, next run queued for 7 s | The click is remembered; the counter still shows 0 |
| 5 s | Waiting for 7 s | The hold ends, the remembered click runs it, shows 5, held back until 10 s |
| 7 s | Runs, shows 7, next run queued for 12 s | Held back until 10 s |
| 12 s | Runs, shows 12 | Unchanged until the next click |

The times are approximate: a run starts in its turn on the scheduler once its time has come.

The demo shows why the two are separate calls. One line in each reaction decides whether the interval is a longest wait or a shortest gap, and the rest of the reaction stays the same. Because each call only moves one of the two times a reaction carries, its start time or its suspended-until time, a reaction can also use both.


## Timing set during a run

When a run of a reaction starts, its start time and its suspension are reset. A nested run in which the reaction runs itself ([Synchronous calls](synchronous-calls.md)) does not reset them; only the outermost run does. The reaction can therefore call `Trigger(TimeSpan)` or `Suspend(TimeSpan)` during its run, for its next run (cs 2.32), or `RunAfter` and `RunNotBefore` as above.

## Disposal, shutdown and `Execute`

`Reaction.Dispose()` clears the suspension, so the run that detaches the reaction is not held back. Once the reaction is disposed, or its scheduler is shutting down, a delayed trigger or a suspension causes no run (cs 2.33).

`Reaction.Execute()` overrides any timing of the reaction. The reaction runs inline at once, even when it is suspended or waiting for a future start time. The suspension and the start time it had before the inline run are cleared. A suspension or a future start time that the run itself sets stays in place for its next run. A run that was waiting, now or for a future time, is gone (cs 2.34).

## Delayed actions

```csharp
scheduler.Queue(TimeSpan.FromSeconds(3), () => Console.WriteLine("three seconds later"));
reactor.Queue(TimeSpan.FromMilliseconds(500), Refresh);
```

`Scheduler.Queue(TimeSpan delay, Action action)` queues the action like `Queue(Action)`, but the action does not run before `delay` has passed. `Reactor.Queue(TimeSpan delay, Action action)` does the same on the reactor's scheduler; on a disposed reactor it does nothing. The action is not a reaction: its reads are not recorded, and an exception from it is logged. An action still waiting for its delay when the shutdown begins does not run (cs 3.23).

---

*Spec references: §16.1–16.12; cs 2.25–2.34, 3.23. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← The Reactive attribute and the source generator](reactive-attribute.md) · [Topics](../index.md) · [Synchronous calls →](synchronous-calls.md)
