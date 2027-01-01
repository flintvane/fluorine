from __future__ import annotations

import gc
import weakref
import pytest

from fluorine import FakeClock, Reactive, ReactiveException, Reactor, Register, Reaction, Scheduler


def test_dynamic_dependency_maintenance():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    cond = Register(True)
    a = Register(1)
    b = Register(10)
    seen: list[int] = []

    reactor.add(lambda: seen.append(a.value if cond.value else b.value))
    clock.drain()
    assert seen == [1]

    b.value = 20  # not currently read
    clock.drain()
    assert seen == [1]

    cond.value = False
    clock.drain()
    assert seen == [1, 20]

    a.value = 2  # dropped dependency
    clock.drain()
    assert seen == [1, 20]

    b.value = 30
    clock.drain()
    assert seen == [1, 20, 30]


def test_pause_context_manager_and_callable_reentrant():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    a = Register(1)
    b = Register(10)
    c = Register(100)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        assert Reaction.is_recording is True
        _ = a.value
        with Reaction.pause():
            assert Reaction.is_recording is False
            _ = b.value
            with Reaction.pause():
                assert Reaction.is_recording is False
                _ = c.value
            assert Reaction.is_recording is False
        assert Reaction.is_recording is True
        val = Reaction.pause(lambda: b.value + 1)
        assert val == b._value + 1
        assert Reaction.is_recording is True

    reactor.add(rx)
    clock.drain()
    assert runs == 1

    b.value = 20
    c.value = 200
    clock.drain()
    assert runs == 1

    a.value = 2
    clock.drain()
    assert runs == 2


def test_pause_scope_double_and_stale_dispose():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    a = Register(1)
    b = Register(10)
    leaked_scope = None
    runs = 0

    def rx():
        nonlocal leaked_scope, runs
        runs += 1
        if runs == 1:
            leaked_scope = Reaction.pause()
            # Intentionally undisposed: pause ends with this run
            _ = b.value
            _ = a.value
        else:
            # Disposing stale scope during a new pause must NOT resume recording
            with Reaction.pause():
                assert leaked_scope is not None
                leaked_scope.dispose()
                leaked_scope.dispose()
                assert Reaction.is_recording is False
                _ = b.value
            assert Reaction.is_recording is True
            _ = a.value

    r = reactor.add(rx)
    assert r is not None
    clock.drain()
    assert runs == 1
    r.trigger()
    clock.drain()
    assert runs == 2
    b.value = 99
    clock.drain()
    assert runs == 2


def test_disposal_drops_subscriptions_and_skips_queued():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    a = Register(1)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        _ = a.value

    r = reactor.add(rx)
    assert r is not None
    r.dispose()
    clock.drain()
    assert runs == 0

    # Recreate, run once, queue again, dispose before second run
    r2 = reactor.add(rx)
    assert r2 is not None
    clock.drain()
    assert runs == 1
    a.value = 2
    r2.dispose()
    clock.drain()
    assert runs == 1


def test_exceptions_logged_not_propagated():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append

    a = Register(1)
    after = 0

    def bad():
        if a.value == 1:
            raise ValueError("oops")

    def good():
        nonlocal after
        _ = a.value
        after += 1

    reactor.add(bad)
    reactor.add(good)
    clock.drain()
    assert len(errors) == 1
    assert isinstance(errors[0], ValueError)
    assert after == 1


def test_computed_and_dispose_old():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    src = Register(1)
    disposed: list[int] = []

    class Resource:
        def __init__(self, n: int):
            self.n = n

        def dispose(self):
            disposed.append(self.n)

    out: Register[Resource | None] = Register(None)
    reactor.computed(out, lambda: Resource(src.value), dispose_old=True)
    clock.drain()
    assert out.value is not None and out.value.n == 1
    assert disposed == []

    src.value = 2
    clock.drain()
    assert out.value is not None and out.value.n == 2
    assert disposed == [1]


def test_weak_reactor_collected_when_unreferenced():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    ran = 0

    def make_weak() -> weakref.ref[Reactor]:
        reactor = Reactor(sched, keep_alive=False)
        reactor.add(lambda: None)
        return weakref.ref(reactor)

    ref = make_weak()
    # Queued run must not keep the weak reactor alive
    gc.collect()
    assert ref() is None
    clock.drain()
    assert ran == 0


def test_weak_reactor_kept_alive_by_live_register():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reg = Register(1)
    seen: list[int] = []

    def make_weak() -> weakref.ref[Reactor]:
        reactor = Reactor(sched, keep_alive=False)
        reactor.add(lambda: seen.append(reg.value))
        clock.drain()
        return weakref.ref(reactor)

    ref = make_weak()
    gc.collect()
    # Subscribed to live reg, so reactor stays alive
    assert ref() is not None
    reg.value = 2
    clock.drain()
    assert seen == [1, 2]

    # Once reg is also gone, both can be collected
    del reg
    gc.collect()
    assert ref() is None


def test_subscription_kept_when_read_normally_and_paused():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        _ = reg.value
        Reaction.pause(lambda: reg.value)

    reactor.add(rx)
    clock.drain()
    reg.value = 1
    clock.drain()
    assert runs == 2


def test_own_write_seen_at_once_and_queues_one_later_run():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    seen: list[int] = []

    def rx():
        if reg.value == 0:
            reg.value = 4
        seen.append(reg.value)

    reactor.add(rx)
    clock.drain()
    assert seen == [4, 4]


def test_triggers_before_run_coalesce_and_keep_first_queue_position():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    order: list[str] = []
    record = False

    first = reactor.add(lambda: order.append("r1") if record else None)
    second = reactor.add(lambda: order.append("r2") if record else None)
    clock.drain()
    record = True
    scheduler.queue(lambda: order.append("a1"))
    first.trigger()
    reactor.queue(lambda: order.append("a2"))
    second.trigger()
    scheduler.queue(lambda: order.append("a3"))
    first.trigger()
    clock.drain()
    assert order == ["a1", "r1", "a2", "r2", "a3"]


def test_self_trigger_goes_to_end_of_queue():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    order: list[str] = []
    go = False
    second = reactor.add(lambda: order.append("r2") if go else None)
    third = reactor.add(lambda: order.append("r3") if go else None)

    def first_fn():
        value = reg.value
        if not go:
            return
        order.append("r1")
        if value == 0:
            second.trigger()
            third.trigger()
        if value < 3:
            reg.value = value + 1

    first = reactor.add(first_fn)
    clock.drain()
    go = True
    first.trigger()
    clock.drain()
    assert order == ["r1", "r2", "r3", "r1", "r1", "r1"]


def test_several_writes_from_one_reaction_seen_together():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    a, b = Register(0), Register(0)
    seen: list[tuple[int, int]] = []
    write = False

    def writer_fn():
        if not write:
            return
        a.value = 1
        b.value = 2

    writer = reactor.add(writer_fn)
    reactor.add(lambda: seen.append((a.value, b.value)))
    clock.drain()
    seen.clear()
    write = True
    writer.trigger()
    clock.drain()
    assert seen == [(1, 2)]


def test_pause_returns_value_and_restores_recording_when_function_throws():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    tracked, hidden = Register(0), Register(1)
    runs = 0
    peeked = 0

    def boom():
        raise RuntimeError("x")

    def rx():
        nonlocal runs, peeked
        runs += 1
        peeked = Reaction.pause(lambda: hidden.value)
        with pytest.raises(RuntimeError, match="x"):
            Reaction.pause(boom)
        _ = tracked.value

    reactor.add(rx)
    clock.drain()
    assert peeked == 1
    hidden.value = 5
    clock.drain()
    assert runs == 1
    tracked.value = 1
    clock.drain()
    assert runs == 2


def test_pause_outside_reaction_does_nothing():
    scope = Reaction.pause()
    scope.dispose()
    scope.dispose()
    assert Reaction.pause(lambda: 7) == 7
    assert Reaction.is_recording is False
    Reaction.run_after(10)
    Reaction.run_not_before(10)


def test_writes_made_while_paused_still_trigger():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        value = reg.value

        def paused():
            if value == 0:
                reg.value = 1

        Reaction.pause(paused)

    reactor.add(rx)
    clock.drain()
    assert reg.value == 1
    assert runs == 2


def test_null_lambda_is_empty_and_null_actions_ignored():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    reaction = reactor.add(None)
    scheduler.queue(None)
    scheduler.queue(None, 10)
    reactor.queue(None)
    clock.drain()
    assert reaction is not None
    assert not reaction.is_disposed


def test_run_that_disposes_itself_ignores_reads_after_dispose():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    a, b = Register(0), Register(0)
    runs = 0
    self_ref: list[Reaction] = []

    def rx():
        nonlocal runs
        _ = a.value
        self_ref[0].dispose()
        _ = b.value
        runs += 1

    self_ref.append(reactor.add(rx))
    clock.drain()
    assert runs == 1
    a.value = 1
    b.value = 1
    clock.drain()
    assert runs == 1


def test_clear_and_reactor_dispose_dispose_every_reaction():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    first = 0
    second = 0

    def f():
        nonlocal first
        first += 1
        _ = reg.value

    reactor.add(f)
    clock.drain()
    reactor.clear()
    reg.value = 1
    clock.drain()
    assert first == 1

    def s():
        nonlocal second
        second += 1
        _ = reg.value

    r2 = reactor.add(s)
    clock.drain()
    assert second == 1
    reactor.dispose()
    assert r2.is_disposed
    reg.value = 2
    clock.drain()
    assert second == 1


def test_computed_rejects_reactive_collections_up_front():
    from fluorine import (
        ReactiveArray,
        ReactiveDictionary,
        ReactiveHashedDictionary,
        ReactiveHashedSet,
        ReactiveList,
        ReactiveMultiDictionary,
        ReactiveQueue,
        ReactiveSet,
        ReactiveSortedDictionary,
        ReactiveSortedSet,
    )

    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    collections = [
        ReactiveList(), ReactiveArray(2), ReactiveQueue(), ReactiveSet(),
        ReactiveSortedSet(), ReactiveHashedSet(), ReactiveDictionary(),
        ReactiveSortedDictionary(), ReactiveHashedDictionary(), ReactiveMultiDictionary(),
    ]
    for col in collections:
        with pytest.raises(ReactiveException, match="plain Register"):
            reactor.computed(col, lambda: None)
    clock.drain()


def test_dictionary_version_repr_is_readable():
    from fluorine import ReactiveDictionary

    text = repr(ReactiveDictionary({"a": 1}).value)
    assert text == "DictionaryVersion({'a': 1})"
    assert "EqMap" not in text
