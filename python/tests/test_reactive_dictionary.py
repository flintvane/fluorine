from __future__ import annotations

from fluorine import FakeClock, Reactor, Scheduler
from fluorine.reactive_dictionary import ReactiveDictionary
from fluorine.reactive_list import ChangeKind


def test_dictionary_per_key_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    d = ReactiveDictionary({"a": 1})
    a_seen: list[int | None] = []
    b_seen: list[bool] = []
    count_seen: list[int] = []

    reactor.add(lambda: a_seen.append(d.get("a")))
    reactor.add(lambda: b_seen.append("b" in d))
    reactor.add(lambda: count_seen.append(len(d)))
    clock.drain()
    assert (a_seen, b_seen, count_seen) == ([1], [False], [1])

    v1 = d.value
    d["c"] = 3
    clock.drain()
    assert (a_seen, b_seen, count_seen) == ([1], [False], [1, 2])

    d["a"] = 10
    clock.drain()
    # count subscribes to the whole dictionary, so a value replacement reruns it
    assert (a_seen, b_seen, count_seen) == ([1, 10], [False], [1, 2, 2])

    d["b"] = 2
    clock.drain()
    assert b_seen == [False, True]

    del d["c"]
    v2 = d.value
    diff = {(c.kind, c.key, c.value, c.old_value) for c in v2.diff(v1)}
    assert diff == {
        (ChangeKind.UPDATED, "a", 10, 1),
        (ChangeKind.ADDED, "b", 2, None),
    }
