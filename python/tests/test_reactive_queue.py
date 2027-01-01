from __future__ import annotations

from fluorine import FakeClock, Reactor, Scheduler
from fluorine.reactive_queue import ReactiveQueue


def test_queue_double_ended_and_head_tail_signals():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    q = ReactiveQueue([10, 20])

    heads: list[int | None] = []
    tails: list[int | None] = []

    def watch_head():
        try:
            heads.append(q.peek_front())
        except IndexError:
            heads.append(None)

    def watch_tail():
        try:
            tails.append(q.peek_back())
        except IndexError:
            tails.append(None)

    reactor.add(watch_head)
    reactor.add(watch_tail)
    clock.drain()
    assert (heads, tails) == ([10], [20])

    q.push_back(30)
    clock.drain()
    assert heads == [10]
    assert tails == [20, 30]

    q.push_front(5)
    clock.drain()
    assert heads == [10, 5]
    assert tails == [20, 30]

    assert q.pop_front() == 5
    assert q.pop_back() == 30
    clock.drain()
    assert heads[-1] == 10
    assert tails[-1] == 20
