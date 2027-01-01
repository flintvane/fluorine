from __future__ import annotations

import pytest

from fluorine import FakeClock, ReactiveException, Reactor, Register, Reaction, Scheduler


def test_execute_inline_and_cycle_guard():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(1)
    seen: list[int] = []

    r = reactor.add(lambda: seen.append(reg.value))
    assert r is not None
    # Execute inline before clock drains
    r.execute()
    assert seen == [1]
    # Queued run was unscheduled by execute
    clock.drain()
    assert seen == [1]

    # Executing while recording raises ReactiveException
    outer_err: list[BaseException] = []

    def outer():
        try:
            r.execute()
        except ReactiveException as e:
            outer_err.append(e)

    reactor.add(outer)
    clock.drain()
    assert len(outer_err) == 1

    # Executing a reaction inside itself (even when paused) raises ReactiveException
    self_err: list[BaseException] = []
    r_self: list[Reaction | None] = [None]

    def self_rx():
        with Reaction.pause():
            try:
                assert r_self[0] is not None
                r_self[0].execute()
            except ReactiveException as e:
                self_err.append(e)

    r_self[0] = reactor.add(self_rx)
    clock.drain()
    assert len(self_err) == 1
