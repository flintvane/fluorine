from __future__ import annotations
import random
from fluorine.reactive_dictionary import DictChange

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


def test_hashed_dictionary_custom_key_equals_and_constant_hash():
    d = ReactiveHashedDictionary(key_equals=lambda a, b: a.lower() == b.lower(), hash_fn=lambda k: -1)
    d.set("A", 1)
    assert d.contains_key("a")
    d.set("a", 2)
    assert len(d) == 1 and d.get("A") == 2
    assert d.value.keys == ("A",)


def test_hashed_dictionary_apply_and_seeded_random_edits_under_constant_hash():
    d = ReactiveHashedDictionary({"a": 1}, hash_fn=lambda k: 0)
    assert d.apply([DictChange(ChangeKind.ADDED, "b", 2), DictChange(ChangeKind.REMOVED, "a")]) is True
    assert dict(d.items()) == {"b": 2}
    rng = random.Random(5)
    ref: dict[int, int] = {}
    d = ReactiveHashedDictionary(hash_fn=lambda k: 0)
    for _ in range(400):
        key = rng.randrange(12)
        if rng.random() < 0.7:
            val = rng.randrange(4)
            d.set(key, val)
            ref[key] = val
        else:
            d.remove(key)
            ref.pop(key, None)
        assert dict(d.items()) == ref


def test_hashed_dictionary_shares_untouched_branches_across_edits():
    d = ReactiveHashedDictionary((i, i) for i in range(64))
    v1 = d.value
    d.set(5, 5)
    assert d.value is v1
    d.set(100, 1)
    d.remove(3)
    v2 = d.value
    assert v1.count == 64 and v1.contains_key(3) and not v1.contains_key(100)
    shared = [a is b for a, b in zip(v1._root.children, v2._root.children)]
    assert any(shared) and not all(shared)
    assert len(v2.diff(v1)) == 2


def test_ReactiveHashedDictionary_contains_key_subscribes_to_presence_only():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    d = ReactiveHashedDictionary({"a": 1})
    presence = []
    values = []
    missing = []
    reactor.add(lambda: presence.append(d.contains_key("a")))
    reactor.add(lambda: values.append(d.get("a")))
    reactor.add(lambda: missing.append("b" in d))
    clock.drain()
    assert presence == [True]
    assert missing == [False]

    d["a"] = 2                      # value replaced: presence unchanged
    clock.drain()
    assert presence == [True]
    assert values == [1, 2]

    d["b"] = 5                      # missing key appears
    clock.drain()
    assert missing == [False, True]
    assert presence == [True]

    del d["a"]
    clock.drain()
    assert presence == [True, False]

    d["a"] = 3
    clock.drain()
    assert presence == [True, False, True]

    d.clear()
    clock.drain()
    assert presence == [True, False, True, False]
    assert missing == [False, True, False]

    d.apply([DictChange(ChangeKind.ADDED, "a", 7)])
    clock.drain()
    assert presence[-1] is True
    n = len(presence)
    d.apply([DictChange(ChangeKind.UPDATED, "a", 8)])
    clock.drain()
    assert len(presence) == n, "apply that only updates a value must not wake presence readers"
    d.apply([DictChange(ChangeKind.REMOVED, "a")])
    clock.drain()
    assert presence[-1] is False
