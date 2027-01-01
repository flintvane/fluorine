[← Registers](registers.md) · [Topics](../index.md) · [Schedulers and timing →](schedulers-and-timing.md)

# 3. Reactors, reactions, pausing, and weak lifetimes

## Creating reactions

```python
reactor = Reactor(scheduler)
r = reactor.add("sync", lambda: print(x.value))
```

`Reactor` resolves its scheduler as explicit `scheduler` → `Scheduler.current` → `Scheduler.default`, raising `ReactiveException` if none is available.

## Computed values and `when`

```python
full: Register[str] = Register("")
reactor.computed(full, lambda: f"{first.value} {last.value}", dispose_old=False)

reactor.when(lambda: ready.value, lambda: print("ready"))
```

`when` always queues its first check, disposes the waiting reaction before calling the action, and runs the action paused.

## Pausing recording

```python
with Reaction.pause():
    v = untracked.value          # not subscribed

v2 = Reaction.pause(lambda: untracked.value)
```

`Reaction.pause()` is reentrant and bound to the reaction run that created it.

## Weak reactors (`keep_alive=False`)

Pass `keep_alive=False` so the scheduler and its queue hold the reactor weakly. Once the owner and all subscribed registers drop references, the reactor can be garbage-collected (on `gc.collect()` in CPython; PyPy collects on its own GC schedule).

[← Registers](registers.md) · [Topics](../index.md) · [Schedulers and timing →](schedulers-and-timing.md)
