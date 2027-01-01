from __future__ import annotations
import random
import pytest
from fluorine import ReactiveException
from fluorine.reactive_set import SetChange

import pytest
from fluorine import ReactiveException

from fluorine import ChangeKind, FakeClock, ReactiveSortedSet, Reactor, Scheduler


def test_sorted_set_order_subscriptions_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    s = ReactiveSortedSet([5, 1, 3])
    assert list(s.value) == [1, 3, 5]
    assert s[1] == 3

    has2: list[bool] = []
    reactor.add(lambda: has2.append(2 in s))
    clock.drain()
    assert has2 == [False]

    v1 = s.value
    s.add(4)
    clock.drain()
    assert has2 == [False]

    s.add(2)
    s.remove(5)
    clock.drain()
    assert has2 == [False, True]
    assert list(s.value) == [1, 2, 3, 4]

    diff = [(c.kind, c.item) for c in s.value.diff(v1)]
    assert diff == [
        (ChangeKind.ADDED, 2),
        (ChangeKind.ADDED, 4),
        (ChangeKind.REMOVED, 5),
    ]


def test_sorted_set_diff_rejects_picture_from_another_collection():
    a = ReactiveSortedSet([1])
    b = ReactiveSortedSet([1])
    assert a.value.diff(a.value) == []
    assert len(a.value.diff(None)) == 1
    with pytest.raises(ReactiveException):
        a.value.diff(b.value)
    assert ReactiveSortedSet.Version is type(a.value)
    with pytest.raises(AttributeError):
        a.value.count = 0


def test_sorted_set_descending_comparer_and_bulk_changes():
    s = ReactiveSortedSet([1, 3, 2], compare=lambda a, b: b - a)
    assert list(s.value) == [3, 2, 1]
    assert s.set([2, 4]) is True
    assert list(s.value) == [4, 2]
    assert s.apply([SetChange(ChangeKind.ADDED, 5), SetChange(ChangeKind.REMOVED, 2)]) is True
    assert list(s.value) == [5, 4]
    with pytest.raises(ReactiveException):
        s.apply([SetChange(ChangeKind.ADDED, 5)])
    assert list(s.value) == [5, 4]


def test_sorted_set_matches_reference_across_seeded_random_edits():
    rng = random.Random(1234)
    s = ReactiveSortedSet()
    ref: set[int] = set()
    for _ in range(400):
        item = rng.randrange(30)
        if rng.random() < 0.6:
            assert s.add(item) == (item not in ref)
            ref.add(item)
        else:
            assert s.remove(item) == (item in ref)
            ref.discard(item)
        assert list(s.value) == sorted(ref)


def test_sorted_set_presence_reactions():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    s = ReactiveSortedSet([1])
    seen = []
    reactor.add(lambda: seen.append(2 in s))
    clock.drain()
    s.add(3)
    clock.drain()
    assert seen == [False]
    s.add(2)
    clock.drain()
    assert seen == [False, True]


def test_sorted_set_shares_untouched_blocks_and_keeps_old_picture():
    s = ReactiveSortedSet(range(0, 80, 2))
    v1 = s.value
    assert s.add(20) is False
    assert s.value is v1
    s.add(100)
    v2 = s.value
    assert list(v1) == list(range(0, 80, 2))
    assert 100 in v2
    assert v1._root is not v2._root
    assert v1._root.children[0] is v2._root.children[0]
    assert [(c.kind, c.item) for c in v2.diff(v1)] == [(ChangeKind.ADDED, 100)]
