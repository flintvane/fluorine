from __future__ import annotations

import pytest

from fluorine import FakeClock, Reactive, ReactiveException, Reactor, Scheduler
from fluorine.reactive_dictionary import DictChange, ReactiveDictionary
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


def test_dictionary_nan_is_one_key_and_keeps_first_key_instance():
    a = float("nan")
    b = float("nan")
    d = ReactiveDictionary({a: 1})
    assert d.contains_key(b)
    assert d.set(b, 2) is True
    assert len(d) == 1
    assert d.get(a) == 2
    assert d.value.keys[0] is a


def test_dictionary_presence_is_separate_from_value():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    d = ReactiveDictionary({"a": 1})
    presence = []
    values = []
    missing = []
    reactor.add(lambda: presence.append("a" in d))
    reactor.add(lambda: values.append(d.get("a")))
    reactor.add(lambda: missing.append(d.try_get_value("b")))
    clock.drain()
    d["a"] = 2
    clock.drain()
    assert presence == [True]
    assert values == [1, 2]
    assert missing == [(False, None)]
    d["b"] = 5
    clock.drain()
    assert missing[-1] == (True, 5)
    d.clear()
    clock.drain()
    assert presence == [True, False]


def test_dictionary_get_subscribes_before_missing_key_raises():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    errors = []
    Reactive.unhandled_exception = errors.append
    d = ReactiveDictionary()
    runs = 0
    seen = []

    def rx():
        nonlocal runs
        runs += 1
        seen.append(d["k"])

    reactor.add(rx)
    clock.drain()
    assert runs == 1 and len(errors) == 1
    d["k"] = 3
    clock.drain()
    assert seen == [3]


def test_dictionary_apply_orders_removed_added_updated_and_rejects_bad_recipe():
    d = ReactiveDictionary({"a": 1, "b": 2})
    assert d.apply([
        DictChange(ChangeKind.UPDATED, "a", 10),
        DictChange(ChangeKind.REMOVED, "b"),
        DictChange(ChangeKind.ADDED, "c", 3),
    ]) is True
    assert dict(d.value.items()) == {"a": 10, "c": 3}
    before = d.value
    with pytest.raises(ReactiveException):
        d.apply([DictChange(ChangeKind.REMOVED, "zz")])
    with pytest.raises(ReactiveException):
        d.apply([DictChange(ChangeKind.ADDED, "a", 1)])
    assert d.value is before


def test_dictionary_diff_rejects_picture_from_another_dictionary():
    a = ReactiveDictionary({"x": 1})
    b = ReactiveDictionary({"x": 1})
    assert a.value.diff(a.value) == []
    assert len(a.value.diff(None)) == 1
    with pytest.raises(ReactiveException):
        a.value.diff(b.value)
    assert ReactiveDictionary.Version is type(a.value)
    with pytest.raises(AttributeError):
        a.value.count = 3


def test_dictionary_enumeration_subscribes_to_whole_dictionary():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    d = ReactiveDictionary({"a": 1})
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        list(d)

    reactor.add(rx)
    clock.drain()
    d["a"] = 2
    clock.drain()
    assert runs == 2


def test_dictionary_apply_notifies_presence_only_for_added_or_removed_keys():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    d = ReactiveDictionary({"a": 1, "b": 2})
    has_a, has_b, has_c, val_a = [], [], [], []
    reactor.add(lambda: has_a.append("a" in d))
    reactor.add(lambda: has_b.append("b" in d))
    reactor.add(lambda: has_c.append("c" in d))
    reactor.add(lambda: val_a.append(d.get("a")))
    clock.drain()
    d.apply([
        DictChange(ChangeKind.UPDATED, "a", 5),
        DictChange(ChangeKind.REMOVED, "b"),
        DictChange(ChangeKind.ADDED, "c", 3),
    ])
    clock.drain()
    assert has_a == [True]
    assert has_b == [True, False]
    assert has_c == [False, True]
    assert val_a == [1, 5]


def test_dictionary_throwing_value_comparer_reaches_writer_and_stores_nothing():
    def bad(a, b):
        raise ValueError("cmp")

    d = ReactiveDictionary({"a": 1}, value_equals=bad)
    before = d.value
    with pytest.raises(ValueError, match="cmp"):
        d["a"] = 2
    assert d.value is before
    assert d.get("a") == 1


def test_dictionary_refuses_whole_assignment_pointing_to_set():
    d = ReactiveDictionary()
    with pytest.raises(TypeError, match="set\\(key, value\\)"):
        d.set_value(None)
    with pytest.raises(TypeError, match="set\\(key, value\\)"):
        d.exchange(None)


def test_dictionary_apply_rejects_bad_recipe_without_publishing_and_nets_changes():
    d = ReactiveDictionary({"a": 1, "b": 2})
    before = d.value
    with pytest.raises(TypeError):
        d.apply(None)
    with pytest.raises(ReactiveException):
        d.apply([DictChange(ChangeKind.UPDATED, "missing", 1)])
    assert d.value is before
    assert d.apply([
        DictChange(ChangeKind.ADDED, "a", 1),
        DictChange(ChangeKind.REMOVED, "a"),
    ]) is False
    assert d.value is before
    assert d.apply([DictChange(ChangeKind.UPDATED, "a", 1)]) is False


def test_dictionary_construction_copies_source_and_picture_reads_do_not_subscribe():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    src = [("a", 1)]
    d = ReactiveDictionary(src, name="dict")
    src.append(("b", 2))
    assert d.name == "dict" and d.count == 1
    picture = d.value
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        _ = picture.count

    reactor.add(rx)
    clock.drain()
    d.set("c", 3)
    clock.drain()
    assert runs == 1
    assert picture.count == 1
    d.set("a", 1)
    assert d.value is not picture or d.count == 2
