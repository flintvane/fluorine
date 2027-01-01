from __future__ import annotations

import gc
import weakref
import pytest

from fluorine import FakeClock, Reactive, Reactor, Register, Reaction, Scheduler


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
