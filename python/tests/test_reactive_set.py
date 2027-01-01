from __future__ import annotations
import pytest

from fluorine import FakeClock, ReactiveException, Reactor, Scheduler
from fluorine.reactive_list import ChangeKind
from fluorine.reactive_set import ReactiveSet, SetChange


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


def test_set_nan_is_one_element():
    s = ReactiveSet([float("nan")])
    assert float("nan") in s
    assert s.add(float("nan")) is False
    assert len(s) == 1
    assert float("nan") in s.value


def test_set_bulk_set_and_apply():
    s = ReactiveSet([1, 2])
    assert s.set([2, 3]) is True
    assert set(s.value) == {2, 3}
    assert s.set([3, 2]) is False
    assert s.apply([SetChange(ChangeKind.REMOVED, 2), SetChange(ChangeKind.ADDED, 4)]) is True
    assert set(s.value) == {3, 4}
    before = s.value
    with pytest.raises(ReactiveException):
        s.apply([SetChange(ChangeKind.ADDED, 3)])
    with pytest.raises(ReactiveException):
        s.apply([SetChange(ChangeKind.REMOVED, 9)])
    assert s.value is before
    with pytest.raises(TypeError):
        s.set(None)


def test_set_apply_updated_replaces_instance_without_presence_change():
    class Item:
        def __init__(self, key, tag):
            self.key = key
            self.tag = tag

        def __hash__(self):
            return hash(self.key)

        def __eq__(self, other):
            return isinstance(other, Item) and other.key == self.key

    first = Item(1, "a")
    s = ReactiveSet([first])
    replacement = Item(1, "b")
    assert s.apply([SetChange(ChangeKind.UPDATED, replacement)]) is True
    assert next(iter(s.value)) is replacement


def test_set_diff_rejects_picture_from_another_set():
    a = ReactiveSet([1])
    b = ReactiveSet([1])
    with pytest.raises(ReactiveException):
        a.value.diff(b.value)
    assert ReactiveSet.Version is type(a.value)
    assert a.value.diff(None)[0].kind == ChangeKind.ADDED
