from __future__ import annotations

import pytest

from fluorine import FakeClock, Reactive, ReactiveException, Reaction, Reactor, Scheduler
from fluorine.reactive_list import ChangeKind, ReactiveList


def test_list_per_index_count_and_presence_subscriptions():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    lst = ReactiveList([10, 20])

    idx0_runs = 0
    count_runs = 0
    has30_runs = 0

    reactor.add(lambda: (lst[0], None))
    def watch_idx0():
        nonlocal idx0_runs
        _ = lst[0]
        idx0_runs += 1
    def watch_count():
        nonlocal count_runs
        _ = len(lst)
        count_runs += 1
    def watch_has30():
        nonlocal has30_runs
        _ = 30 in lst
        has30_runs += 1

    reactor.add(watch_idx0)
    reactor.add(watch_count)
    reactor.add(watch_has30)
    clock.drain()
    assert (idx0_runs, count_runs, has30_runs) == (1, 1, 1)

    # Updating index 1 does not wake idx0 or has30; count subscribes to the whole list
    lst[1] = 25
    clock.drain()
    assert (idx0_runs, count_runs, has30_runs) == (1, 2, 1)

    # Appending 30 wakes count and has30, not idx0
    lst.append(30)
    clock.drain()
    assert (idx0_runs, count_runs, has30_runs) == (1, 3, 2)

    # Appending second 30 wakes count, NOT has30 (still present)
    lst.append(30)
    clock.drain()
    assert (idx0_runs, count_runs, has30_runs) == (1, 4, 2)


def test_list_negative_and_oob_index_semantics():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    lst = ReactiveList([1])
    oob_runs = 0
    neg_runs = 0

    def watch_oob():
        nonlocal oob_runs
        oob_runs += 1
        try:
            _ = lst[1]
        except IndexError:
            pass

    def watch_neg():
        nonlocal neg_runs
        neg_runs += 1
        try:
            _ = lst[-1]
        except IndexError:
            pass

    reactor.add(watch_oob)
    reactor.add(watch_neg)
    clock.drain()
    assert (oob_runs, neg_runs) == (1, 1)

    # Filling index 1 wakes watch_oob, NOT watch_neg
    lst.append(2)
    clock.drain()
    assert (oob_runs, neg_runs) == (2, 1)


def test_list_snapshot_and_diff():
    lst = ReactiveList(["a", "b"])
    v1 = lst.value
    lst[1] = "B"
    lst.append("c")
    v2 = lst.value
    assert list(v1) == ["a", "b"]
    assert list(v2) == ["a", "B", "c"]
    changes = v2.diff(v1)
    assert [(c.kind, c.index, c.value, c.old_value) for c in changes] == [
        (ChangeKind.UPDATED, 1, "B", "b"),
        (ChangeKind.ADDED, 2, "c", None),
    ]


def _read_index(lst, index):
    try:
        return lst[index]
    except IndexError:
        return "missing"


def test_list_construction_copies_source_and_exposes_version():
    source = ["a", "b"]
    lst = ReactiveList(source)
    source.append("c")
    source[0] = "z"
    assert list(lst) == ["a", "b"]
    assert ReactiveList.Version is type(lst.value)
    assert lst.count == 2
    with pytest.raises(TypeError):
        ReactiveList(None)
    with pytest.raises(ReactiveException):
        ReactiveList([1], equals="nope")


def test_list_construction_does_not_subscribe_creator():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs = 0
    created = []

    def rx():
        nonlocal runs
        runs += 1
        created.append(ReactiveList([1, 2]))

    reactor.add(rx)
    clock.drain()
    created[0].append(3)
    clock.drain()
    assert runs == 1


def test_list_insert_remove_and_replace_edits():
    lst = ReactiveList(["b", "d"])
    lst.insert(0, "a")
    lst.insert(2, "c")
    lst.insert(lst.count, "e")
    lst.append("f")
    assert list(lst) == ["a", "b", "c", "d", "e", "f"]
    picture = lst.value
    with pytest.raises(IndexError):
        lst.insert(-1, "z")
    with pytest.raises(IndexError):
        lst.insert(7, "z")
    with pytest.raises(TypeError):
        lst.insert(1.5, "z")
    assert lst.value is picture

    dup = ReactiveList(["a", "b", "a"])
    assert dup.remove("missing") is False
    assert dup.remove("a") is True
    assert list(dup) == ["b", "a"]

    rem = ReactiveList(["a", "b", "c"])
    rem.remove_at(1)
    assert list(rem) == ["a", "c"]
    picture = rem.value
    with pytest.raises(IndexError):
        rem.remove_at(2)
    with pytest.raises(IndexError):
        rem.remove_at(-1)
    assert rem.value is picture

    kept = {"id": 1}
    rep = ReactiveList([kept, "b"])
    assert rep.set_at(0, kept) is False
    assert rep.set_at(1, "c") is True
    assert list(rep) == [kept, "c"]


def test_list_nan_equal_and_negative_zero_is_python_equal():
    lst = ReactiveList([float("nan"), 0.0])
    assert lst.contains(float("nan"))
    assert lst.index_of(float("nan")) == 0
    assert lst.set_at(0, float("nan")) is False
    # Python equality: -0.0 == 0.0, unlike JS Object.is
    assert lst.set_at(1, -0.0) is False


def test_list_iteration_walks_snapshot():
    lst = ReactiveList(["a", "b", "c"])
    seen = []
    for item in lst:
        seen.append(item)
        if item == "a":
            lst.remove_at(0)
    assert seen == ["a", "b", "c"]
    assert list(lst) == ["b", "c"]


def test_list_indexes_follow_insert_and_removal():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList(["a", "b", "c"])
    seen = [[], [], [], []]
    for index in range(4):
        reactor.add(lambda index=index: seen[index].append(_read_index(lst, index)))
    clock.drain()
    lst.insert(1, "x")
    clock.drain()
    assert seen[0] == ["a"]
    assert seen[1] == ["b", "x"]
    assert seen[2] == ["c", "b"]
    assert seen[3] == ["missing", "c"]

    lst2 = ReactiveList(["a", "b", "c"])
    seen2 = [[], [], []]
    for index in range(3):
        reactor.add(lambda index=index: seen2[index].append(_read_index(lst2, index)))
    clock.drain()
    lst2.remove_at(1)
    clock.drain()
    assert seen2[0] == ["a"]
    assert seen2[1] == ["b", "c"]
    assert seen2[2] == ["c", "missing"]


def test_list_shifted_position_with_equal_value_is_skipped():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList(["a", "b", "b"])
    seen = [[], [], []]
    for index in range(3):
        reactor.add(lambda index=index: seen[index].append(_read_index(lst, index)))
    clock.drain()
    lst.remove_at(1)
    clock.drain()
    assert seen[1] == ["b"]
    assert seen[2] == ["b", "missing"]
    lst.insert(0, "a")
    clock.drain()
    assert seen[0] == ["a"]
    assert seen[1] == ["b", "a"]
    assert seen[2] == ["b", "missing", "b"]


def test_list_past_end_read_runs_when_position_becomes_present():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    errors = []
    Reactive.unhandled_exception = errors.append
    lst = ReactiveList()
    runs = 0
    seen = []

    def rx():
        nonlocal runs
        runs += 1
        seen.append(lst[0])

    reactor.add(rx)
    clock.drain()
    assert runs == 1
    assert len(errors) == 1
    lst.append("a")
    clock.drain()
    assert runs == 2
    assert seen == ["a"]


def test_list_clear_notifies_occupied_positions_and_present_values():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList(["a", "a", "b"])
    seen = {i: [] for i in (0, 1, 2, 4)}
    has_c = []
    for index in (0, 1, 2, 4):
        reactor.add(lambda index=index: seen[index].append(_read_index(lst, index)))
    reactor.add(lambda: has_c.append("c" in lst))
    clock.drain()
    lst.clear()
    clock.drain()
    assert seen[0] == ["a", "missing"]
    assert seen[2] == ["b", "missing"]
    assert seen[4] == ["missing"]
    assert has_c == [False]
    lst.clear()
    clock.drain()
    assert seen[0] == ["a", "missing"]
    lst.append("z")
    clock.drain()
    assert seen[0] == ["a", "missing", "z"]
    assert seen[1] == ["a", "missing"]


def test_list_index_of_subscribes_to_whole_list():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList(["a", "b"])
    found = []
    present = []
    reactor.add(lambda: found.append(lst.index_of("a")))
    reactor.add(lambda: present.append("a" in lst))
    clock.drain()
    lst.set_at(1, "c")
    clock.drain()
    assert found == [0, 0]
    assert present == [True]
    lst.remove("a")
    clock.drain()
    assert found == [0, 0, -1]


def test_list_picture_reads_do_not_subscribe_and_picture_is_frozen():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList(["a", "b"])
    picture = lst.value
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        _ = (picture.count, picture.at(0), picture.contains("b"), picture.index_of("missing"))

    reactor.add(rx)
    clock.drain()
    lst.append("c")
    clock.drain()
    assert runs == 1
    assert list(picture) == ["a", "b"]
    with pytest.raises(AttributeError):
        picture.count = 9
    with pytest.raises(TypeError):
        picture.diff(object())


def test_list_writes_coalesce_and_writer_is_not_rescheduled():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList()
    seen = []
    reactor.add(lambda: seen.append(list(lst)))
    clock.drain()
    lst.append("a")
    lst.insert(0, "b")
    lst.set_at(1, "c")
    lst.remove("b")
    assert seen == [[]]
    clock.drain()
    assert seen == [[], ["c"]]

    runs = 0

    def writer():
        nonlocal runs
        runs += 1
        if runs == 1:
            lst.append(1)
            lst.clear()

    reactor.add(writer)
    clock.drain()
    assert runs == 1


def test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList()
    runs = 0

    def paused():
        nonlocal runs
        runs += 1
        Reaction.pause(lambda: (lst.count, lst.value, "a" in lst, _read_index(lst, 0)))

    reactor.add(paused)
    clock.drain()
    lst.append("a")
    clock.drain()
    assert runs == 1

    other = 0

    def watch():
        nonlocal other
        other += 1
        _ = lst.count

    reaction = reactor.add(watch)
    clock.drain()
    lst.append("b")
    reaction.dispose()
    clock.drain()
    assert other == 1


def test_list_diff_orders_updates_added_and_removed():
    lst = ReactiveList(["a", "b", "c"])
    before = lst.value
    lst.set_at(1, "B")
    lst.append("d")
    changes = lst.value.diff(before)
    assert [(c.kind, c.index) for c in changes] == [(ChangeKind.UPDATED, 1), (ChangeKind.ADDED, 3)]
    shorter = ReactiveList(["a"])
    removed = shorter.value.diff(before)
    assert [c.kind for c in removed] == [ChangeKind.REMOVED, ChangeKind.REMOVED]
    assert before.diff(before) == []
    assert len(before.diff(None)) == 3


def test_list_custom_equals_and_throwing_equals_and_whole_assignment():
    lst = ReactiveList(["a"], name="names", equals=lambda x, y: x.lower() == y.lower())
    assert lst.name == "names"
    assert lst.contains("A")
    assert lst.set_at(0, "A") is False
    with pytest.raises(TypeError):
        lst.set_value(["b"])

    def bad(x, y):
        raise ValueError("bad equals")

    broken = ReactiveList(["a"], equals=bad)
    with pytest.raises(ValueError, match="bad equals"):
        broken.contains("a")
    assert list(broken.value) == ["a"]


def test_list_removes_only_first_equal_element_and_rejects_bad_indexes():
    lst = ReactiveList(["a", "b", "a"])
    assert lst.remove("a") is True
    assert list(lst) == ["b", "a"]
    picture = lst.value
    with pytest.raises((IndexError, TypeError)):
        lst.set_at(-1, "z")
    with pytest.raises((IndexError, TypeError)):
        lst.insert(1.5, "z")
    assert lst.value is picture


def test_list_pop_supports_negative_indexes_like_python_list():
    lst = ReactiveList(["a", "b", "c", "d"])
    assert lst.pop(-2) == "c"
    assert lst.pop(-1) == "d"
    assert lst.pop(-2) == "a"
    assert lst.pop() == "b"
    assert list(lst.value) == []
    lst = ReactiveList(["a", "b"])
    for bad in (-3, 2):
        with pytest.raises(IndexError, match="pop index out of range"):
            lst.pop(bad)
    with pytest.raises(TypeError):
        lst.pop("0")
    with pytest.raises(IndexError, match="pop from empty list"):
        ReactiveList().pop(-1)
    assert list(lst.value) == ["a", "b"]
    # at() still rejects negative indexes before recording (JavaScript parity).
    with pytest.raises(IndexError):
        lst.at(-1)


def test_list_pop_negative_index_notifies_shifted_readers():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    lst = ReactiveList(["a", "b", "c"])
    seen = []
    reactor.add(lambda: seen.append(lst.at(1)))
    clock.drain()
    assert seen == ["b"]
    assert lst.pop(-2) == "b"
    clock.drain()
    assert seen == ["b", "c"]
