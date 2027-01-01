from __future__ import annotations

from fluorine import FakeClock, Reactor, Scheduler
from fluorine.reactive_array import ReactiveArray
from fluorine.reactive_list import ChangeKind


def test_array_per_index_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    arr = ReactiveArray(3, fill=0)
    seen0: list[int] = []
    reactor.add(lambda: seen0.append(arr[0]))
    clock.drain()
    assert seen0 == [0]

    v1 = arr.value
    arr[1] = 42
    clock.drain()
    assert seen0 == [0]

    arr[0] = 7
    clock.drain()
    assert seen0 == [0, 7]

    v2 = arr.value
    changes = v2.diff(v1)
    assert [(c.kind, c.index, c.value, c.old_value) for c in changes] == [
        (ChangeKind.UPDATED, 0, 7, 0),
        (ChangeKind.UPDATED, 1, 42, 0),
    ]
