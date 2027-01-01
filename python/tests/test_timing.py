from __future__ import annotations

from datetime import timedelta
import pytest

from fluorine import FakeClock, ReactiveException, Reactor, Register, Reaction, Scheduler


def test_run_after_and_timedelta():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    times: list[float] = []

    def rx():
        times.append(clock.now())
        if len(times) == 1:
            Reaction.run_after(0.5)
        elif len(times) == 2:
            Reaction.run_after(timedelta(milliseconds=250))

    reactor.add(rx)
    clock.drain()
    assert times == [0.0]
    clock.advance(0.4)
    assert times == [0.0]
    clock.advance(0.1)
    assert times == [0.0, 0.5]
    clock.advance(0.25)
    assert times == [0.0, 0.5, 0.75]


def test_run_not_before_holds_trigger():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(0)
    seen: list[tuple[float, int]] = []

    def rx():
        seen.append((clock.now(), reg.value))
        if reg.value == 0:
            Reaction.run_not_before(1.0)

    reactor.add(rx)
    clock.drain()
    assert seen == [(0.0, 0)]

    # Trigger during hold still counts, but waits until t=1.0
    clock.advance(0.3)
    reg.value = 1
    clock.drain()
    assert seen == [(0.0, 0)]

    clock.advance(0.69)
    assert seen == [(0.0, 0)]

    clock.advance(0.02)
    assert seen == [(0.0, 0), (1.0, 1)]


def test_earlier_trigger_moves_run_earlier_later_does_not():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    times: list[float] = []

    r = reactor.add(lambda: times.append(clock.now()))
    assert r is not None
    clock.drain()
    assert times == [0.0]

    r.trigger(1.0)
    r.trigger(2.0)  # later: ignored
    r.trigger(0.4)  # earlier: moves up
    clock.advance(0.39)
    assert times == [0.0]
    clock.advance(0.02)
    assert times == [0.0, 0.4]
    clock.advance(2.0)
    assert times == [0.0, 0.4]


def test_run_after_outside_reaction_does_nothing():
    Reaction.run_after(0.1)
    Reaction.run_not_before(0.1)


def test_ordinary_trigger_or_write_moves_future_start_to_now():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        _ = reg.value

    reaction = reactor.add(rx)
    clock.drain()
    reaction.trigger(5.0)
    reaction.trigger()
    clock.drain()
    assert runs == 2

    reaction.trigger(5.0)
    reg.value = 1
    clock.drain()
    assert runs == 3
    clock.advance(5.0)
    assert runs == 3


def test_later_suspension_holds_queued_reaction():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs = 0

    def rx():
        nonlocal runs
        runs += 1

    reaction = reactor.add(rx)
    clock.drain()
    reaction.suspend(0.8)
    reaction.suspend(0.1)
    reaction.trigger()
    clock.advance(0.799)
    assert runs == 1
    clock.advance(0.001)
    assert runs == 2
    clock.advance(1.0)
    assert runs == 2


def test_suspension_alone_does_not_run_reaction():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs = 0

    def rx():
        nonlocal runs
        runs += 1

    reaction = reactor.add(rx)
    clock.drain()
    reaction.suspend(0.2)
    clock.advance(0.5)
    assert runs == 1
    reaction.trigger()
    clock.drain()
    assert runs == 2


def test_later_of_future_start_and_suspension_wins():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        if runs == 1:
            Reaction.run_after(1.0)
            Reaction.run_not_before(0.5)

    reactor.add(rx)
    clock.drain()
    clock.advance(0.499)
    assert runs == 1
    clock.advance(0.001)
    assert runs == 1
    clock.advance(0.5)
    assert runs == 2


def test_dispose_clears_suspension():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        _ = reg.value

    reaction = reactor.add(rx)
    clock.drain()
    reaction.suspend(10.0)
    reaction.dispose()
    clock.drain()
    reg.value = 1
    clock.drain()
    assert runs == 1


def test_delayed_action_waits_and_is_dropped_when_shutdown_begins():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    hits = {"a": 0, "b": 0, "dropped": 0}

    def a():
        hits["a"] += 1

    def b():
        hits["b"] += 1

    def dropped():
        hits["dropped"] += 1

    scheduler.queue(a, 0.8)
    reactor.queue(b, 0.8)
    clock.advance(0.799)
    assert hits["a"] == 0 and hits["b"] == 0
    clock.advance(0.001)
    assert hits["a"] == 1 and hits["b"] == 1

    scheduler.queue(dropped, 5.0)
    scheduler.shutdown()
    clock.advance(10.0)
    assert hits["dropped"] == 0
    assert scheduler.is_finished is True


def test_negative_or_nan_delay_rejected():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reaction = reactor.add(lambda: None)
    clock.drain()
    with pytest.raises(ReactiveException):
        reaction.trigger(-1)
    with pytest.raises(ReactiveException):
        reactor.queue(lambda: None, float("nan"))
