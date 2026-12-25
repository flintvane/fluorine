[← Timed runs](timed-runs.md) · [Topics](../index.md) · [Reactive sets →](reactive-sets.md)

# 20. Synchronous calls

Fluorine is happy to do things in its own time: a change queues a run, and the scheduler runs it when its turn comes. If you really insist on doing things synchronously, here you go. 😉

There are three calls that run work now and return when it has run: `Scheduler.Run(Action)`, `Scheduler.Run<T>(Func<T>)` and `Reaction.Execute()`.

## Running work and waiting for it

```csharp
io.Run(() => File.WriteAllText(path, text.Value));   // returns when the file is written
var person = wpf.Run(() => new Person());             // returns what the function returned
```

`Scheduler.Run(Action)` runs the action on the scheduler and returns when it has run. On the scheduler's own thread it runs the action inline. From any other thread it queues the action, in order with the other work, and waits for it. The action is not a reaction, so its reads subscribe nothing.

- An exception thrown by the action is thrown again in the caller. It is not logged.
- If the scheduler finishes before the action ran, `Run` throws `ReactiveException`.
- A null action does nothing.

`Scheduler.Run<T>(Func<T>)` does the same and returns the result of the function. A null function returns `default(T)`.

Before a shutdown, `Run` waits for the work that must still happen ([Shutting down](shutdown.md)). `scheduler.Run(() => { })` returns once all work queued before it has run.

## Running a reaction now: `Reaction.Execute()`

`Reaction.Execute()` runs the reaction at once, on the caller's stack, on the scheduler of the reaction, and returns when the run has ended. Every scheduler provides it. Adding, triggering and queueing never run a reaction this way.

**Where and when.** `Execute` runs only on the logical thread of the reaction's scheduler, and only when no reaction is recording.

- For a scheduler bound to one thread, such as a thread, WPF or WinForms scheduler, the logical thread is that thread. For a pooled scheduler, it is the thread while it runs one of that scheduler's items.
- No reaction is recording when no reaction runs on the thread, or when the running reaction is paused. A paused reaction can therefore run another reaction with `Execute`.

`Execute` throws `ReactiveException` when it is called off the logical thread, or while a reaction is recording, and the reaction does not run. Once the shutdown of the scheduler has begun, `Execute` does nothing and throws nothing. `Execute` on a disposed reaction runs nothing.

**The run itself.** An inline run is an ordinary run. Its reads are recorded and its dependencies are kept up to date, a write it makes triggers as usual, and an exception from its lambda is logged and does not reach the caller. The same holds for a nested inline run.

While the inline run goes on, the reaction that was running, and its pause state, are set aside. The inline run starts unpaused. When it ends, also when it ended with an exception, the outer reaction continues as before, with the same pause state. During the inline run, `Scheduler.Current` is the scheduler of the reaction and `Reaction.Current` is the reaction being executed; afterwards both are what they were before the call.

**A reaction that runs itself.** When a reaction is executed while it is already running further out, directly or through other reactions executed inline, the nested run is merged into the reaction's outermost run: the reads of every nested run count as reads of the outermost run. When the outermost run has ended, the reaction is subscribed to every register that the outermost run or a nested run read. This applies only to a reaction that runs itself; when a reaction executes a different reaction, each keeps its own reads. The lambda still runs once per call, so its side effects happen each time.

**Ordering.** An inline run does not wait for the queue and may run before reactions that are waiting. It takes the place of a waiting run of the same reaction: if a run of the reaction was already waiting, it is skipped when its turn comes. `Execute` also overrides any timing of the reaction: it runs at once even when the reaction is suspended or waiting for a future start time ([Timed runs](timed-runs.md)).

A trigger after the inline run queues one new run, and further triggers before that run starts are coalesced with it. In a nested run in which the reaction runs itself, a trigger of the reaction queues another run after the outermost run.

[← Timed runs](timed-runs.md) · [Topics](../index.md) · [Reactive sets →](reactive-sets.md)
