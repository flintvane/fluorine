from __future__ import annotations
import random

import pytest
from fluorine import ReactiveException

from fluorine import ChangeKind, FakeClock, ReactiveHashedSet, Reactor, Scheduler


def test_hashed_set_subscriptions_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    s = ReactiveHashedSet(["x", "y"])
    has_z: list[bool] = []
    reactor.add(lambda: has_z.append("z" in s))
    clock.drain()
    assert has_z == [False]

    v1 = s.value
    s.add("w")
    clock.drain()
    assert has_z == [False]

    s.add("z")
    s.remove("x")
    clock.drain()
    assert has_z == [False, True]

    diff = {(c.kind, c.item) for c in s.value.diff(v1)}
    assert diff == {
        (ChangeKind.ADDED, "w"),
        (ChangeKind.ADDED, "z"),
        (ChangeKind.REMOVED, "x"),
    }


def test_hashed_set_diff_rejects_picture_from_another_collection():
    a = ReactiveHashedSet([1])
    b = ReactiveHashedSet([1])
    assert a.value.diff(a.value) == []
    assert len(a.value.diff(None)) == 1
    with pytest.raises(ReactiveException):
        a.value.diff(b.value)
    assert ReactiveHashedSet.Version is type(a.value)
    with pytest.raises(AttributeError):
        a.value.count = 0


def test_hashed_set_custom_equals_and_constant_hash():
    s = ReactiveHashedSet([], equals=lambda a, b: a % 10 == b % 10, hash_fn=lambda x: 0)
    assert s.add(1) is True
    assert s.add(11) is False
    assert 21 in s
    assert list(s.value) == [1]


def test_hashed_set_bulk_and_seeded_random_edits():
    s = ReactiveHashedSet([1])
    assert s.set([2, 3]) is True
    assert sorted(s.value) == [2, 3]
    rng = random.Random(7)
    ref: set[int] = set()
    s = ReactiveHashedSet(hash_fn=lambda x: x % 3)
    for _ in range(400):
        item = rng.randrange(25)
        if rng.random() < 0.5:
            s.add(item)
            ref.add(item)
        else:
            s.remove(item)
            ref.discard(item)
        assert sorted(s.value) == sorted(ref)


def test_hashed_set_shares_untouched_branches_and_diffs_net_changes():
    s = ReactiveHashedSet(range(64))
    v1 = s.value
    assert s.add(5) is False
    assert s.value is v1
    s.add(100)
    s.remove(3)
    v2 = s.value
    assert v1.count == 64 and 100 not in v1 and 3 in v1
    shared = [a is b for a, b in zip(v1._root.children, v2._root.children)]
    assert any(shared) and not all(shared)
    changes = sorted((c.kind.value, c.item) for c in v2.diff(v1))
    assert changes == [("added", 100), ("removed", 3)]
