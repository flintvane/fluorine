from __future__ import annotations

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
