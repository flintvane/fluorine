from __future__ import annotations
import pytest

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


def test_array_construction_and_bad_sources():
    assert list(ReactiveArray(2, fill=5)) == [5, 5]
    src = [1, 2]
    arr = ReactiveArray(src)
    src[0] = 9
    assert list(arr) == [1, 2]
    assert ReactiveArray.Version is type(arr.value)
    with pytest.raises(ValueError):
        ReactiveArray(-1)
    with pytest.raises(TypeError):
        ReactiveArray(None)


def test_array_equal_write_keeps_instance_and_bad_index_rejected():
    kept = [1]
    arr = ReactiveArray([kept])
    picture = arr.value
    assert arr.set_at(0, kept) is False
    assert arr.value is picture
    with pytest.raises(IndexError):
        arr.set_at(1, 0)
    with pytest.raises(IndexError):
        arr[3]
    with pytest.raises(TypeError):
        arr[0.5]
    assert arr.value is picture


def test_array_whole_readers_and_slot_readers():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    arr = ReactiveArray([1, 2])
    whole = []
    slot1 = []
    reactor.add(lambda: whole.append(list(arr)))
    reactor.add(lambda: slot1.append(arr[1]))
    clock.drain()
    arr[0] = 1
    clock.drain()
    assert len(whole) == 1 and slot1 == [2]
    arr[0] = 5
    clock.drain()
    assert whole == [[1, 2], [5, 2]]
    assert slot1 == [2]
    arr[1] = 6
    clock.drain()
    assert slot1 == [2, 6]


def test_array_past_end_read_records_nothing_and_picture_is_frozen():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    arr = ReactiveArray([1])
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        try:
            arr[4]
        except IndexError:
            pass

    reactor.add(rx)
    clock.drain()
    arr[0] = 2
    clock.drain()
    # past-end index can never exist in a fixed array, so it is not subscribed
    assert runs == 1
    picture = arr.value
    with pytest.raises(AttributeError):
        picture.count = 1
    with pytest.raises(TypeError):
        picture.diff("x")


def test_array_iteration_subscribes_to_whole_array():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    arr = ReactiveArray([1, 2])
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        for _ in arr:
            break

    reactor.add(rx)
    clock.drain()
    arr[1] = 3
    clock.drain()
    assert runs == 2
