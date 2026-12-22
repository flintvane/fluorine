[← The Reactive attribute and the source generator](reactive-attribute.md) · [Topics](../index.md) · [Synchronous calls →](synchronous-calls.md)

# 19. Timed runs

A reaction normally runs in its turn on the scheduler soon after it is triggered. Timed runs add time to that: a reaction can be triggered for a later time, a reaction can be held back for a while, and an action can be queued to run after a delay.

Timed scheduling is built into the base `Scheduler` class, which keeps the queue with its due times. Every scheduler therefore honours timed scheduling and runs `Trigger(TimeSpan)`, `Suspend(TimeSpan)`, `RunAfter`, `RunNotBefore` and `Queue(TimeSpan, Action)` at the times given, whether it is built in or written by you. The built-in ones are `ThreadScheduler`, `PooledScheduler`, `DispatcherScheduler`, `WinFormsScheduler` and the Blazor schedulers. `PooledScheduler` waits for a delayed item on a `Timer`, so no pool thread is held while the item waits. `DispatcherScheduler` waits on a `DispatcherTimer`, so it holds nothing on the dispatcher while the item waits. `WinFormsScheduler` waits on a `System.Windows.Forms.Timer` on the UI thread, so it holds nothing on the message loop while the item waits. The scheduler that Blazor WebAssembly registers is a pooled scheduler. The Blazor circuit scheduler (Interactive Server) waits on a `Timer`, so it holds nothing on the circuit while the item waits.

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

`demos/TimingDemo` is a small WPF window that puts the two approaches side by side, and `demos/TimingDemo.WinForms` is the same demo as a WinForms form. The WPF `App` attaches a `DispatcherScheduler`, and the WinForms form attaches a `WinFormsScheduler` in `OnLoad`; both honour timed runs, and the model `TimingData` is created on that thread. Both projects compile the same `TimingData.cs`. The window shows the seconds since it started (a clock that ticks every second), the number of **Fetch** clicks, and three panels. The first two panels each show one counter with the seconds since start as of its last run, and how often its reaction has run. Both panel reactions read `Clicks`, which **Fetch** increases. They differ only in the timing call they make. The third panel is a [conditional timer](#a-conditional-timer).

```csharp
using Fluorine;

namespace TimingDemo;

// The model behind the window. It has no reference to WPF; the window
// binds it as its DataContext.
//
// Two reactions show the seconds since the window started, and both read
// Clicks, which the Fetch button increases. They differ only in the timing
// call they make:
//
//   UpdatePermissive  calls RunAfter(5 s): each run queues the next run
//                     five seconds later. The counter updates at least once
//                     every five seconds, and sooner when Fetch is clicked.
//   UpdateProhibitive calls RunNotBefore(5 s): each run holds the reaction
//                     back for five seconds and queues nothing. The counter
//                     updates at most once every five seconds, however
//                     often Fetch is clicked.
//
// UpdateClock calls RunAfter(1 s), so ElapsedSeconds ticks every second
// and shows the time the two counters are compared against. It does not
// read Clicks, so the button does not affect it.
//
// Each reaction counts its own runs in a plain field and publishes the
// count in a property. Reading the property instead would subscribe the
// reaction to its own run count.
public partial class TimingData : AutoNotify
{
    [Reactive] public partial int ElapsedSeconds { get; set; }

    [Reactive] public partial int PermissiveSeconds { get; set; }

    [Reactive] public partial int PermissiveRuns { get; set; }

    [Reactive] public partial int ProhibitiveSeconds { get; set; }

    [Reactive] public partial int ProhibitiveRuns { get; set; }

    [Reactive] public partial int Clicks { get; set; }

    [Reactive]
    public void UpdateClock()
    {
        Reaction.RunAfter(TimeSpan.FromSeconds(1));
        ElapsedSeconds = SecondsSinceStart();
    }

    [Reactive]
    public void UpdatePermissive()
    {
        Reaction.RunAfter(TimeSpan.FromSeconds(5));
        _ = Clicks;
        using (Reaction.Pause())
            ++PermissiveRuns;
        PermissiveSeconds = SecondsSinceStart();
    }

    [Reactive]
    public void UpdateProhibitive()
    {
        Reaction.RunNotBefore(TimeSpan.FromSeconds(5));
        _ = Clicks;
        using (Reaction.Pause())
            ++ProhibitiveRuns;
        ProhibitiveSeconds = SecondsSinceStart();
    }

    [Reactive] public partial bool Run { get; set; }
    [Reactive] public partial int TimerRuns { get; set; }
    [Reactive] public void SimpleTimer()
    {
        using (Reaction.Pause())
            TimerRuns++;
        if (Run)
            Reaction.RunAfter(TimeSpan.FromSeconds(0.25));
    }



    private readonly long startedAt = Scheduler.Now;

    private int SecondsSinceStart() => (int)((Scheduler.Now - startedAt) / 1000);
}
```

The `[Reactive]` methods are reactions ([The Reactive attribute](reactive-attribute.md)). `UpdatePermissive` and `UpdateProhibitive` each run once when the model is created, and again when `Clicks` changes or their timing allows it.

**The clock.** `UpdateClock` calls `RunAfter(1 second)` on every run, so `ElapsedSeconds` ticks every second. It does not read `Clicks`, so **Fetch** does not affect it. The clock is the time the two counters are read against: a counter that shows less than the clock has not run for a while.

**The left panel, permissive.** `UpdatePermissive` calls `RunAfter(5 seconds)` on every run, so each run queues the next one five seconds later. Left alone, the counter updates every five seconds. A click on **Fetch** changes `Clicks`, which triggers the reaction and moves its start to now, so the counter updates at once. That run calls `RunAfter` again, and the five-second rhythm starts over from there. The reaction runs at least once every five seconds, and sooner whenever the button asks. Its run count keeps growing even when nobody clicks.

**The right panel, prohibitive.** `UpdateProhibitive` calls `RunNotBefore(5 seconds)` on every run, which holds the reaction back for five seconds. It queues no next run, so without a click the counter stays as it is, and its run count stays at 1. A click while the hold lasts is remembered, and the counter updates when the hold ends. A click after the hold has ended updates the counter at once. The reaction runs at most once every five seconds, however often the button is clicked.

| Time | Left panel (`RunAfter`) | Right panel (`RunNotBefore`) |
|---|---|---|
| 0 s | Runs at creation, shows 0, 1 run, next run queued for 5 s | Runs at creation, shows 0, 1 run, held back until 5 s |
| 2 s, **Fetch** clicked | Runs at once, shows 2, 2 runs, next run queued for 7 s | The click is remembered; the counter still shows 0, 1 run |
| 5 s | Waiting for 7 s | The hold ends, the remembered click runs it, shows 5, 2 runs, held back until 10 s |
| 7 s | Runs, shows 7, 3 runs, next run queued for 12 s | Held back until 10 s |
| 12 s | Runs, shows 12, 4 runs | Unchanged until the next click, 2 runs |

The times are approximate: a run starts in its turn on the scheduler once its time has come.

The demo shows why the two are separate calls. One line in each reaction decides whether the interval is a longest wait or a shortest gap, and the rest of the reaction stays the same. Because each call only moves one of the two times a reaction carries, its start time or its suspended-until time, a reaction can also use both.


## A conditional timer

A reaction that calls `RunAfter` on every run keeps running for as long as it lives. Put that call behind a condition, and one reactive value starts and stops the loop. In `TimingData`, the third panel of TimingDemo is such a timer:

```csharp
[Reactive] public partial bool Run { get; set; }
[Reactive] public partial int TimerRuns { get; set; }
[Reactive] public void SimpleTimer()
{
    using (Reaction.Pause())
        TimerRuns++;
    if (Run)
        Reaction.RunAfter(TimeSpan.FromSeconds(0.25));
}
```

`SimpleTimer` counts its runs in `TimerRuns`. The increment is inside `Reaction.Pause()`, so the reaction does not subscribe to its own run count. Then it reads `Run`. The **Run timer** check box in the window writes `Run`.

- **While `Run` is true**, every run calls `RunAfter(0.25 seconds)`, which queues the next run a quarter of a second later. The reaction runs four times a second, like a timer.
- **When `Run` becomes false**, the write triggers `SimpleTimer`, because the reaction read `Run`. That run counts itself, finds `Run` false, and skips `RunAfter`. Nothing queues the next run, so the loop stops. There is no timer to stop or dispose.
- **When `Run` becomes true again**, the write triggers `SimpleTimer` once more. That run finds `Run` true and calls `RunAfter`, and the loop resumes.

The reaction therefore runs only while `Run` is true, plus one run at the moment `Run` turns false. At the start, `Run` is false, so `SimpleTimer` runs once when the model is created and then waits.

The condition can be any reactive expression, such as a flag, a comparison of registers, or a check on a collection. The reaction reads it on every run, and a change to it wakes the reaction. This makes a cooperative timer: the loop decides at the end of each run whether it continues, and outside code steers it by writing the condition. It also makes a polling loop without a separate timer to manage. The reaction checks whatever it polls, and it keeps polling only while the condition holds, for example while a connection is down or a job is unfinished. When the condition no longer holds, the loop ends by itself, and it starts again when the condition holds once more.


## A clock in Blazor

Content inside `<AutoRender>` is built by a reaction, so it can set its own timing. Both Blazor demos show the time with a clock that refreshes every ten seconds:

```razor
<AutoRender>
    @{ Reaction.RunAfter(TimeSpan.FromSeconds(10)); }
    <p id="clock">@DateTime.Now.ToString("HH:mm:ss")</p>
</AutoRender>
```

Every render of the content calls `RunAfter(10 seconds)`, which queues the next run ten seconds later. That run renders the content again, and the clock moves on. The circuit scheduler of Blazor Interactive Server and the pooled scheduler of Blazor WebAssembly both honour the delay.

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
