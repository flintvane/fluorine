from __future__ import annotations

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
