from __future__ import annotations

import pytest
from fluorine import ReactiveException

from fluorine import ChangeKind, FakeClock, ReactiveHashedDictionary, Reactor, Scheduler


def test_hashed_dictionary_subscriptions_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    d = ReactiveHashedDictionary({"k1": 10, "k2": 20})
    seen_k1: list[int | None] = []
    reactor.add(lambda: seen_k1.append(d.get("k1")))
    clock.drain()
    assert seen_k1 == [10]

    v1 = d.value
    d["k3"] = 30
    clock.drain()
    assert seen_k1 == [10]

    d["k1"] = 100
    del d["k2"]
    clock.drain()
    assert seen_k1 == [10, 100]

    diff = {(c.kind, c.key, c.value, c.old_value) for c in d.value.diff(v1)}
    assert diff == {
        (ChangeKind.UPDATED, "k1", 100, 10),
        (ChangeKind.REMOVED, "k2", None, 20),
        (ChangeKind.ADDED, "k3", 30, None),
    }


def test_hashed_dictionary_diff_rejects_picture_from_another_collection():
    a = ReactiveHashedDictionary({"a": 1})
    b = ReactiveHashedDictionary({"a": 1})
    assert a.value.diff(a.value) == []
    assert len(a.value.diff(None)) == 1
    with pytest.raises(ReactiveException):
        a.value.diff(b.value)
    assert ReactiveHashedDictionary.Version is type(a.value)
    with pytest.raises(AttributeError):
        a.value.count = 0
