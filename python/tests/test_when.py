from __future__ import annotations

from fluorine import FakeClock, Reactive, Reactor, Register, Reaction, Scheduler


def test_when_queued_fires_once_and_runs_paused():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    flag = Register(False)
    other = Register(1)
    fired: list[tuple[bool, int]] = []

    reactor.when(
        lambda: flag.value,
        lambda: fired.append((Reaction.is_recording, other.value)),
    )
    # Never inline
    assert fired == []
    clock.drain()
    assert fired == []

    flag.value = True
    clock.drain()
    assert fired == [(False, 1)]

    # Later changes do not re-fire
    flag.value = False
    clock.drain()
    flag.value = True
    other.value = 2
    clock.drain()
    assert fired == [(False, 1)]


def test_when_cancelled_by_clear_or_dispose():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    flag = Register(False)
    fired = 0

    def bump():
        nonlocal fired
        fired += 1

    reactor.when(lambda: flag.value, bump)
    clock.drain()
    reactor.clear()
    flag.value = True
    clock.drain()
    assert fired == 0


def test_when_exception_in_condition_keeps_waiting():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append

    step = Register(0)
    fired = 0

    def cond():
        v = step.value
        if v == 1:
            raise ValueError("cond-err")
        return v == 2

    def on_done():
        nonlocal fired
        fired += 1

    reactor.when(cond, on_done)
    clock.drain()
    step.value = 1
    clock.drain()
    assert len(errors) == 1
    assert fired == 0

    step.value = 2
    clock.drain()
    assert fired == 1
