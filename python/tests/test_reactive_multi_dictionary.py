from __future__ import annotations
import pytest

from fluorine import ReactiveException
from fluorine.reactive_multi_dictionary import MultiDictChange

from fluorine import ChangeKind, FakeClock, ReactiveMultiDictionary, Reactor, Scheduler


def test_multi_dictionary_subscriptions_and_diff():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    md = ReactiveMultiDictionary([("tags", "a"), ("tags", "b")])

    tags_seen: list[frozenset[str]] = []
    has_c: list[bool] = []
    reactor.add(lambda: tags_seen.append(md["tags"]))
    reactor.add(lambda: has_c.append(md.contains("tags", "c")))
    clock.drain()
    assert tags_seen == [("a", "b")]
    assert has_c == [False]

    v1 = md.value
    md.add("other", "x")
    clock.drain()
    assert len(tags_seen) == 1
    assert has_c == [False]

    md.add("tags", "c")
    md.remove("tags", "a")
    clock.drain()
    assert tags_seen[-1] == ("b", "c")
    assert has_c == [False, True]

    diff = {(c.kind, c.key, c.value) for c in md.value.diff(v1)}
    assert diff == {
        (ChangeKind.ADDED, "other", "x"),
        (ChangeKind.ADDED, "tags", "c"),
        (ChangeKind.REMOVED, "tags", "a"),
    }


def test_multi_dictionary_nan_keys_and_values_unify():
    md = ReactiveMultiDictionary([(float("nan"), float("nan"))])
    assert md.contains_key(float("nan"))
    assert md.contains(float("nan"), float("nan"))
    assert md.add(float("nan"), float("nan")) is False
    assert md.count == 1


def test_multi_dictionary_pair_presence_and_foreign_diff():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    md = ReactiveMultiDictionary([("k", 1)])
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        md.contains("k", 2)

    reactor.add(rx)
    clock.drain()
    md.add("k", 3)
    clock.drain()
    assert runs == 1
    md.add("k", 2)
    clock.drain()
    assert runs == 2
    other = ReactiveMultiDictionary()
    with pytest.raises(ReactiveException):
        md.value.diff(other.value)
    assert ReactiveMultiDictionary.Version is type(md.value)


def test_multi_set_replaces_pairs_and_rejected_apply_leaves_them():
    md = ReactiveMultiDictionary([("a", 1), ("a", 2)])
    assert md.set([("a", 2), ("b", 3)]) is True
    assert sorted(md.value, key=str) == sorted([("a", 2), ("b", 3)], key=str)
    assert md.set([("b", 3), ("a", 2)]) is False
    before = md.value
    with pytest.raises(ReactiveException):
        md.apply([MultiDictChange(ChangeKind.REMOVED, "zz", 1)])
    with pytest.raises(ReactiveException):
        md.apply([MultiDictChange(ChangeKind.UPDATED, "a", 2)])
    assert md.value is before


def test_multi_apply_runs_removed_before_added():
    md = ReactiveMultiDictionary([("a", 1)])
    assert md.apply([
        MultiDictChange(ChangeKind.ADDED, "a", 1),
        MultiDictChange(ChangeKind.REMOVED, "a", 1),
    ]) is False
    assert list(md.value) == [("a", 1)]


def test_multi_key_presence_separate_from_group_and_missing_key_subscribes():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    md = ReactiveMultiDictionary([("a", 1)])
    presence, group, missing = [], [], []
    reactor.add(lambda: presence.append("a" in md))
    reactor.add(lambda: group.append(md["a"]))
    reactor.add(lambda: missing.append("b" in md))
    clock.drain()
    md.add("a", 2)
    clock.drain()
    assert presence == [True]
    assert group[-1] == (1, 2)
    md.add("b", 1)
    clock.drain()
    assert missing == [False, True]
    md.clear()
    clock.drain()
    assert presence == [True, False]


def test_multi_refuses_whole_assignment_pointing_to_set():
    md = ReactiveMultiDictionary()
    with pytest.raises(TypeError, match="set\\(pairs\\)"):
        md.set_value(None)
    with pytest.raises(TypeError, match="set\\(pairs\\)"):
        md.exchange(None)


def test_multi_custom_key_and_value_equality_keeps_first_instances():
    key = {"id": "a", "n": 1}
    value = {"id": 1, "n": 1}
    md = ReactiveMultiDictionary(
        [(key, value), ({"id": "a", "n": 2}, {"id": 1, "n": 9})],
        name="groups",
        key_equals=lambda a, b: a["id"] == b["id"],
        value_equals=lambda a, b: a["id"] == b["id"],
    )
    assert md.name == "groups"
    assert md.count == 1
    assert md.value.keys[0] is key
    assert md[key][0] is value
    assert md.add({"id": "a"}, {"id": 1}) is False


def test_multi_compare_orders_keys_and_values_without_equals():
    md = ReactiveMultiDictionary(
        [({'id': 'b'}, {'id': 2, 'n': 9}), ({'id': 'a'}, {'id': 2, 'n': 1}), ({'id': 'b'}, {'id': 1, 'n': 3})],
        key_equals=lambda a, b: False,
        value_equals=lambda a, b: False,
        key_compare=lambda a, b: (a['id'] > b['id']) - (a['id'] < b['id']),
        value_compare=lambda a, b: a['id'] - b['id'],
    )
    assert [k['id'] for k in md.value.keys] == ['a', 'b']
    assert [v['id'] for v in md[{'id': 'b'}]] == [1, 2]
    assert md.add({'id': 'a'}, {'id': 2}) is False
    assert md.contains({'id': 'b'}, {'id': 1}) is True


def test_multi_reuses_empty_picture_after_last_pair_leaves():
    md = ReactiveMultiDictionary()
    empty = md.value
    md.add("a", 1)
    md.remove("a", 1)
    assert md.value is empty
    md.add("a", 1)
    md.clear()
    assert md.value is empty
    filled = ReactiveMultiDictionary([("a", 1)])
    filled.clear()
    cleared = filled.value
    filled.clear()
    assert filled.value is cleared
    assert cleared is not empty
