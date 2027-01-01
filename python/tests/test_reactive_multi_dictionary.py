from __future__ import annotations
import pytest

from fluorine import ReactiveException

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
    assert tags_seen == [frozenset({"a", "b"})]
    assert has_c == [False]

    v1 = md.value
    md.add("other", "x")
    clock.drain()
    assert len(tags_seen) == 1
    assert has_c == [False]

    md.add("tags", "c")
    md.remove("tags", "a")
    clock.drain()
    assert tags_seen[-1] == frozenset({"b", "c"})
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
