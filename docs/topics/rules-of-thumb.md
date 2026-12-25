[← Async code inside a reaction](async.md) · [Topics](../index.md) · [The Reactive attribute and the source generator →](reactive-attribute.md)

# 17. Rules of thumb

A short checklist, with the reasons behind each rule.

## One entry, one exit

A reaction is a plain call that starts, works and ends (§10.1). Nested message pumps, such as a modal dialog (`ShowDialog`), `Application.DoEvents` or `Dispatcher.PushFrame`, are outside the specification and are not a supported way of using Fluorine (§14.6).

A nested pump runs other code in the middle of the reaction. Its writes are then mixed with other work, and reads from the other code are attributed to the running reaction (§14.6). To show a dialog from a reaction, queue it:

```csharp
reactor.Add(() =>
{
    if (error.Value != null)
    {
        string message = error.Value;
        reactor.Queue(() => MessageBox.Show(message));   // runs after the reaction
    }
});
```

## One reaction per thread

At most one reaction runs per thread (§10.4, cs 3.15), except an inline run inside a paused reaction ([Synchronous calls](synchronous-calls.md)). Starting a reaction on a thread while another one is recording is a fatal error. The second reaction does not start, and a `ReactiveException` is thrown (§10.4, cs 3.16).

## Checklist

- Create a scheduler for every loop thread before creating reactors ([Schedulers](schedulers.md)).
- An `AutoNotify` object needs no `Dispose` to be freed. A plain `Reactor` lives until `Dispose` or shutdown unless it is created with `keepAlive: false`. Dispose a reactor to stop its reactions early ([Reactors and lifetimes](reactors.md)).
- Store immutable values with value equality ([Equality](equality.md)).
- Put state that must stay consistent into one aggregate register ([Threads and consistency](threads-and-consistency.md)).
- Tolerate glitches across threads; trust the run guarantee ([When reactions run](when-reactions-run.md)).
- Pause around code whose reads are not dependencies ([Pausing](pausing.md)).
- Create objects with their own reactions once, and reuse them ([Derived values](derived-values.md)).
- In `async` lambdas, read first and await later ([Async](async.md)).
- Attach a handler to `Reactive.UnhandledException` ([Errors and logging](errors-and-logging.md)).
- Finish the work that must happen, then end with `Reactive.Shutdown()`; work that is still queued does not run ([Shutting down](shutdown.md)).

---

*Spec references: §10, §14.6; cs 3.15, 3.16. (§ = spec/semantics.md 0.10, cs = spec/semantics-cs.md 0.6)*

[← Async code inside a reaction](async.md) · [Topics](../index.md) · [The Reactive attribute and the source generator →](reactive-attribute.md)
