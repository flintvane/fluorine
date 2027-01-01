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


def test_run_after_outside_reaction_raises():
    with pytest.raises(ReactiveException):
        Reaction.run_after(0.1)
    with pytest.raises(ReactiveException):
        Reaction.run_not_before(0.1)
