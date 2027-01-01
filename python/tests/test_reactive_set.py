from __future__ import annotations

from fluorine import FakeClock, Reactor, Scheduler
from fluorine.reactive_list import ChangeKind
from fluorine.reactive_set import ReactiveSet


def test_set_per_item_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    s = ReactiveSet([1, 2])
    has3: list[bool] = []
    counts: list[int] = []

    reactor.add(lambda: has3.append(3 in s))
    reactor.add(lambda: counts.append(len(s)))
    clock.drain()
    assert (has3, counts) == ([False], [2])

    v1 = s.value
    assert s.add(4) is True
    assert s.add(4) is False
    clock.drain()
    assert (has3, counts) == ([False], [2, 3])

    s.add(3)
    s.remove(1)
    clock.drain()
    assert has3 == [False, True]

    v2 = s.value
    diff = {(c.kind, c.item) for c in v2.diff(v1)}
    assert diff == {
        (ChangeKind.ADDED, 3),
        (ChangeKind.ADDED, 4),
        (ChangeKind.REMOVED, 1),
    }
