from __future__ import annotations

import pytest
from fluorine import ReactiveException

from fluorine import ChangeKind, FakeClock, ReactiveSortedDictionary, Reactor, Scheduler


def test_sorted_dictionary_order_subscriptions_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    d = ReactiveSortedDictionary([("c", 3), ("a", 1), ("b", 2)])
    assert d.keys() == ("a", "b", "c")

    seen_b: list[int | None] = []
    reactor.add(lambda: seen_b.append(d.get("b")))
    clock.drain()
    assert seen_b == [2]

    v1 = d.value
    d["d"] = 4
    clock.drain()
    assert seen_b == [2]

    d["b"] = 20
    del d["a"]
    clock.drain()
    assert seen_b == [2, 20]

    diff = [(c.kind, c.key, c.value, c.old_value) for c in d.value.diff(v1)]
    assert diff == [
        (ChangeKind.REMOVED, "a", None, 1),
        (ChangeKind.UPDATED, "b", 20, 2),
        (ChangeKind.ADDED, "d", 4, None),
    ]


def test_sorted_dictionary_diff_rejects_picture_from_another_collection():
    a = ReactiveSortedDictionary({"a": 1})
    b = ReactiveSortedDictionary({"a": 1})
    assert a.value.diff(a.value) == []
    assert len(a.value.diff(None)) == 1
    with pytest.raises(ReactiveException):
        a.value.diff(b.value)
    assert ReactiveSortedDictionary.Version is type(a.value)
    with pytest.raises(AttributeError):
        a.value.count = 0
