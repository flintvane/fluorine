from __future__ import annotations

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
