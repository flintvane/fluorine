from __future__ import annotations

import pytest

from fluorine import FakeClock, Reactor, Scheduler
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
