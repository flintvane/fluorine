from __future__ import annotations

import math
import pytest

from fluorine import FakeClock, ReactiveException, Reactor, Register, Scheduler, Signal


def test_register_initial_and_read_write():
    r = Register(10, name="age")
    assert r.name == "age"
    assert r.value == 10
    assert r.set_value(20) is True
    assert r.value == 20
    assert r.set_value(20) is False


def test_register_nan_equality():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(float("nan"))
    runs = 0

    def on_change():
        nonlocal runs
        _ = reg.value
        runs += 1

    reactor.add(on_change)
    clock.drain()
    assert runs == 1

    # NaN == NaN is equal by default, so writing NaN again does not retrigger
    assert reg.set_value(float("nan")) is False
    clock.drain()
    assert runs == 1

    assert reg.set_value(1.5) is True
    clock.drain()
    assert runs == 2
    assert math.isfinite(reg.value)


def test_register_custom_equals_and_throwing_equals():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register("hello", equals=lambda a, b: a.lower() == b.lower())
    seen: list[str] = []
    reactor.add(lambda: seen.append(reg.value))
    clock.drain()
    assert seen == ["hello"]

    assert reg.set_value("HELLO") is False
    clock.drain()
    assert seen == ["hello"]

    assert reg.set_value("world") is True
    clock.drain()
    assert seen == ["hello", "world"]

    # Non-callable equals raises ReactiveException
    with pytest.raises(ReactiveException):
        Register(1, equals="not-callable")  # type: ignore[arg-type]

    # Throwing equals stores nothing and triggers nothing
    def bad_eq(a, b):
        raise ValueError("boom")

    r2 = Register(1, equals=bad_eq)
    hits = 0
    reactor.add(lambda: (r2.value, None))
    clock.drain()
    with pytest.raises(ValueError, match="boom"):
        r2.value = 2
    assert r2._value == 1


def test_register_exchange():
    r = Register(1)
    assert r.exchange(1) == (False, 1)
    assert r.exchange(2) == (True, 1)
    assert r.value == 2


def test_signal_record_and_trigger():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    sig = Signal("ping")
    count = 0

    def rx():
        nonlocal count
        sig.record_read()
        count += 1

    reactor.add(rx)
    clock.drain()
    assert count == 1
    sig.trigger_reactions()
    assert count == 1  # never inline
    clock.drain()
    assert count == 2


def test_exchange_does_not_subscribe_the_writer():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(1)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        assert reg.exchange(1) == (False, 1)

    reactor.add(rx)
    clock.drain()
    assert runs == 1
    assert reg.set_value(2) is True
    assert reg.exchange(3) == (True, 2)
    clock.drain()
    assert runs == 1


def test_signal_paused_read_does_not_subscribe():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    refresh = Signal("refresh")
    runs = 0
    paused_runs = 0

    def watch():
        nonlocal runs
        runs += 1
        refresh.record_read()

    def paused():
        nonlocal paused_runs
        paused_runs += 1
        Reaction.pause(lambda: refresh.record_read())

    from fluorine import Reaction

    named = reactor.add("watch", watch)
    reactor.add(paused)
    clock.drain()
    assert named.name == "watch"
    refresh.trigger_reactions()
    clock.drain()
    assert runs == 2
    assert paused_runs == 1
